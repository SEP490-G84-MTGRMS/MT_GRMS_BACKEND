using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class SimplifyTransferSchema : Migration
{
    public const string MigrationId = "20261207120000_SimplifyTransferSchema";

    public const string UpSql = """
        -- 1. Drop obsolete tables (TransferRequestDetails, TransferRequests, TransferStatusHistories)
        DROP TABLE IF EXISTS public."TransferRequestDetails" CASCADE;
        DROP TABLE IF EXISTS public."TransferRequests" CASCADE;
        DROP TABLE IF EXISTS public."TransferStatusHistories" CASCADE;

        -- 2. Simplify Transfers header table to minimal 3NF schema (5 flat statuses + DispatchedBy/ReceivedBy)
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'Transfers') THEN
                ALTER TABLE public."Transfers"
                    ADD COLUMN IF NOT EXISTS "DispatchedBy" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "ReceivedBy" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "CompletedAt" timestamp with time zone NULL,
                    ADD COLUMN IF NOT EXISTS "RowVersion" integer NOT NULL DEFAULT 1;

                -- Backfill flat status: Draft -> Pending, Completed + CompletionResult='Returned' -> Returned
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'CompletionResult'
                ) THEN
                    UPDATE public."Transfers"
                    SET "Status" = 'Returned'
                    WHERE "Status" = 'Completed' AND "CompletionResult" = 'Returned';
                END IF;

                UPDATE public."Transfers"
                SET "Status" = 'Pending'
                WHERE "Status" IN ('Draft', 'DRAFT');

                UPDATE public."Transfers"
                SET "Status" = CASE UPPER("Status")
                    WHEN 'PENDING' THEN 'Pending'
                    WHEN 'INTRANSIT' THEN 'InTransit'
                    WHEN 'IN_TRANSIT' THEN 'InTransit'
                    WHEN 'COMPLETED' THEN 'Completed'
                    WHEN 'RECEIVED' THEN 'Completed'
                    WHEN 'CANCELLED' THEN 'Cancelled'
                    WHEN 'RETURNED' THEN 'Returned'
                    ELSE 'Pending'
                END
                WHERE "Status" NOT IN ('Pending', 'InTransit', 'Completed', 'Cancelled', 'Returned');

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'DispatchedByUserId'
                ) THEN
                    UPDATE public."Transfers"
                    SET "DispatchedBy" = COALESCE("DispatchedBy", "DispatchedByUserId")
                    WHERE "DispatchedBy" IS NULL AND "DispatchedByUserId" IS NOT NULL;
                END IF;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'ReceivedByUserId'
                ) THEN
                    UPDATE public."Transfers"
                    SET "ReceivedBy" = COALESCE("ReceivedBy", "ReceivedByUserId")
                    WHERE "ReceivedBy" IS NULL AND "ReceivedByUserId" IS NOT NULL;
                END IF;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'ReceivedAt'
                ) THEN
                    UPDATE public."Transfers"
                    SET "CompletedAt" = COALESCE("CompletedAt", "ReceivedAt")
                    WHERE "CompletedAt" IS NULL AND "ReceivedAt" IS NOT NULL;
                END IF;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'CancelReason'
                ) THEN
                    UPDATE public."Transfers"
                    SET "Note" = COALESCE(NULLIF("Note", ''), "CancelReason")
                    WHERE "CancelReason" IS NOT NULL AND "CancelReason" <> '';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Transfers' AND column_name = 'DiscrepancyNote'
                ) THEN
                    UPDATE public."Transfers"
                    SET "Note" = COALESCE(NULLIF("Note", ''), "DiscrepancyNote")
                    WHERE "DiscrepancyNote" IS NOT NULL AND "DiscrepancyNote" <> '';
                END IF;

                ALTER TABLE public."Transfers" DROP CONSTRAINT IF EXISTS "FK_Transfers_TransferRequests_TransferRequestId";
                DROP INDEX IF EXISTS public."IX_Transfers_TransferRequestId";
                DROP INDEX IF EXISTS public."IX_Transfers_TenantId_TransferCode";

                ALTER TABLE public."Transfers"
                    DROP COLUMN IF EXISTS "CompletionResult",
                    DROP COLUMN IF EXISTS "Origin",
                    DROP COLUMN IF EXISTS "Priority",
                    DROP COLUMN IF EXISTS "TransferRequestId",
                    DROP COLUMN IF EXISTS "RelatedOrderId",
                    DROP COLUMN IF EXISTS "SubmittedAt",
                    DROP COLUMN IF EXISTS "SubmittedByUserId",
                    DROP COLUMN IF EXISTS "SourceConfirmedAt",
                    DROP COLUMN IF EXISTS "SourceConfirmedByUserId",
                    DROP COLUMN IF EXISTS "DispatchedByUserId",
                    DROP COLUMN IF EXISTS "ReceivedAt",
                    DROP COLUMN IF EXISTS "ReceivedByUserId",
                    DROP COLUMN IF EXISTS "ExpectedDeliveryDate",
                    DROP COLUMN IF EXISTS "CreatedByStaff",
                    DROP COLUMN IF EXISTS "TotalAmount",
                    DROP COLUMN IF EXISTS "DiscrepancyNote",
                    DROP COLUMN IF EXISTS "CancelReason",
                    DROP COLUMN IF EXISTS "CancelledAt",
                    DROP COLUMN IF EXISTS "CancelledByUserId",
                    DROP COLUMN IF EXISTS "HasDiscrepancy",
                    DROP COLUMN IF EXISTS "IsStockReserved",
                    DROP COLUMN IF EXISTS "IsFavorite";

                ALTER TABLE public."Transfers"
                    ALTER COLUMN "Status" TYPE character varying(20),
                    ALTER COLUMN "Status" SET DEFAULT 'Pending',
                    ALTER COLUMN "Note" TYPE character varying(500);

                ALTER TABLE public."Transfers"
                    DROP CONSTRAINT IF EXISTS "CK_Transfers_DifferentBranches",
                    DROP CONSTRAINT IF EXISTS "CK_Transfers_ValidStatus";

                ALTER TABLE public."Transfers"
                    ADD CONSTRAINT "CK_Transfers_DifferentBranches"
                        CHECK ("FromBranchID" <> "ToBranchID"),
                    ADD CONSTRAINT "CK_Transfers_ValidStatus"
                        CHECK ("Status" IN ('Pending', 'InTransit', 'Completed', 'Cancelled', 'Returned'));

                CREATE UNIQUE INDEX IF NOT EXISTS "UX_Transfers_Tenant_Code"
                    ON public."Transfers" ("TenantId", "TransferCode")
                    WHERE "IsDeleted" = false;

                CREATE INDEX IF NOT EXISTS "IX_Transfers_FromBranch_Status"
                    ON public."Transfers" ("TenantId", "FromBranchID", "Status", "CreatedAt")
                    WHERE "IsDeleted" = false;

                CREATE INDEX IF NOT EXISTS "IX_Transfers_ToBranch_Status"
                    ON public."Transfers" ("TenantId", "ToBranchID", "Status", "CreatedAt")
                    WHERE "IsDeleted" = false;

                CREATE INDEX IF NOT EXISTS "IX_Transfers_Completed_Dashboard"
                    ON public."Transfers" ("TenantId", "ToBranchID", "CompletedAt")
                    WHERE "IsDeleted" = false AND "Status" = 'Completed';
            END IF;
        END $$;

        -- 3. Simplify TransferDetails table to minimal 3NF schema (BranchStock FKs, numeric(18,3), numeric(18,4))
        DO $$
        DECLARE
            dup RECORD;
            keeper_id uuid;
            sum_sent numeric(18,3);
            sum_received numeric(18,3);
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'TransferDetails') THEN
                -- Rename legacy BranchStockId -> SourceBranchStockId if present
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'BranchStockId'
                ) AND NOT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'SourceBranchStockId'
                ) THEN
                    ALTER TABLE public."TransferDetails" RENAME COLUMN "BranchStockId" TO "SourceBranchStockId";
                END IF;

                -- Rename legacy UnitPrice -> UnitCost if present
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'UnitPrice'
                ) AND NOT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'UnitCost'
                ) THEN
                    ALTER TABLE public."TransferDetails" RENAME COLUMN "UnitPrice" TO "UnitCost";
                END IF;

                ALTER TABLE public."TransferDetails"
                    ADD COLUMN IF NOT EXISTS "SourceBranchStockId" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "DestinationBranchStockId" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "UnitCost" numeric(18,4) NOT NULL DEFAULT 0.0000;

                -- Backfill SourceBranchStockId for legacy rows that only stored ProductId
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'ProductId'
                ) THEN
                    UPDATE public."TransferDetails" td
                    SET "SourceBranchStockId" = sub."Id"
                    FROM (
                        SELECT DISTINCT ON (t."TransferID", td2."ProductId")
                            td2."TransferDetailID",
                            bs."Id"
                        FROM public."TransferDetails" td2
                        JOIN public."Transfers" t ON t."TransferID" = td2."TransferID"
                        JOIN public."BranchStocks" bs
                            ON bs."TenantId" = td2."TenantId"
                           AND bs."BranchId" = t."FromBranchID"
                           AND bs."ProductId" = td2."ProductId"
                        WHERE td2."SourceBranchStockId" IS NULL
                        ORDER BY t."TransferID", td2."ProductId", bs."IsDeleted" ASC, bs."CreatedAt" ASC
                    ) sub
                    WHERE td."TransferDetailID" = sub."TransferDetailID"
                      AND td."SourceBranchStockId" IS NULL;
                END IF;

                -- Remove orphaned legacy lines without a valid SourceBranchStockId
                DELETE FROM public."TransferDetails"
                WHERE "SourceBranchStockId" IS NULL
                   OR NOT EXISTS (
                       SELECT 1 FROM public."BranchStocks" bs WHERE bs."Id" = "TransferDetails"."SourceBranchStockId"
                   );

                -- Merge duplicate active lines for the same (TenantId, TransferID, SourceBranchStockId)
                FOR dup IN
                    SELECT "TenantId", "TransferID", "SourceBranchStockId"
                    FROM public."TransferDetails"
                    WHERE NOT "IsDeleted"
                    GROUP BY "TenantId", "TransferID", "SourceBranchStockId"
                    HAVING COUNT(*) > 1
                LOOP
                    SELECT "TransferDetailID" INTO keeper_id
                    FROM public."TransferDetails"
                    WHERE NOT "IsDeleted"
                      AND "TenantId" = dup."TenantId"
                      AND "TransferID" = dup."TransferID"
                      AND "SourceBranchStockId" = dup."SourceBranchStockId"
                    ORDER BY "CreatedAt" ASC, "TransferDetailID" ASC
                    LIMIT 1;

                    SELECT COALESCE(SUM("SentQuantity"), 0), COALESCE(SUM("ReceivedQuantity"), 0)
                    INTO sum_sent, sum_received
                    FROM public."TransferDetails"
                    WHERE NOT "IsDeleted"
                      AND "TenantId" = dup."TenantId"
                      AND "TransferID" = dup."TransferID"
                      AND "SourceBranchStockId" = dup."SourceBranchStockId";

                    UPDATE public."TransferDetails"
                    SET "SentQuantity" = GREATEST(sum_sent, 0.001),
                        "ReceivedQuantity" = LEAST(GREATEST(sum_received, 0), GREATEST(sum_sent, 0.001)),
                        "UpdatedAt" = NOW()
                    WHERE "TransferDetailID" = keeper_id;

                    UPDATE public."TransferDetails"
                    SET "IsDeleted" = true,
                        "UpdatedAt" = NOW()
                    WHERE NOT "IsDeleted"
                      AND "TransferDetailID" <> keeper_id
                      AND "TenantId" = dup."TenantId"
                      AND "TransferID" = dup."TransferID"
                      AND "SourceBranchStockId" = dup."SourceBranchStockId";
                END LOOP;

                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'DiscrepancyReason'
                ) THEN
                    UPDATE public."TransferDetails"
                    SET "Note" = COALESCE(NULLIF("Note", ''), "DiscrepancyReason")
                    WHERE "DiscrepancyReason" IS NOT NULL AND "DiscrepancyReason" <> '';
                END IF;

                UPDATE public."TransferDetails"
                SET "SentQuantity" = 0.001
                WHERE "SentQuantity" <= 0;

                UPDATE public."TransferDetails"
                SET "ReceivedQuantity" = LEAST(GREATEST("ReceivedQuantity", 0), "SentQuantity")
                WHERE "ReceivedQuantity" < 0 OR "ReceivedQuantity" > "SentQuantity";

                UPDATE public."TransferDetails"
                SET "UnitCost" = 0
                WHERE "UnitCost" < 0;

                ALTER TABLE public."TransferDetails" DROP CONSTRAINT IF EXISTS "FK_TransferDetails_Products_ProductId";
                DROP INDEX IF EXISTS public."IX_TransferDetails_ProductId";

                ALTER TABLE public."TransferDetails"
                    DROP COLUMN IF EXISTS "ProductId",
                    DROP COLUMN IF EXISTS "DamagedQuantity",
                    DROP COLUMN IF EXISTS "PackagingUnit",
                    DROP COLUMN IF EXISTS "BatchNumber",
                    DROP COLUMN IF EXISTS "ExpiryDate",
                    DROP COLUMN IF EXISTS "Amount",
                    DROP COLUMN IF EXISTS "LineStatus",
                    DROP COLUMN IF EXISTS "DiscrepancyReason";

                ALTER TABLE public."TransferDetails"
                    ALTER COLUMN "SourceBranchStockId" SET NOT NULL,
                    ALTER COLUMN "SentQuantity" TYPE numeric(18,3),
                    ALTER COLUMN "SentQuantity" SET DEFAULT 0.000,
                    ALTER COLUMN "ReceivedQuantity" TYPE numeric(18,3),
                    ALTER COLUMN "ReceivedQuantity" SET DEFAULT 0.000,
                    ALTER COLUMN "UnitCost" TYPE numeric(18,4),
                    ALTER COLUMN "UnitCost" SET DEFAULT 0.0000,
                    ALTER COLUMN "Note" TYPE character varying(500);

                ALTER TABLE public."TransferDetails"
                    DROP CONSTRAINT IF EXISTS "CK_TransferDetails_SentQty_Positive",
                    DROP CONSTRAINT IF EXISTS "CK_TransferDetails_ReceivedQty_Range",
                    DROP CONSTRAINT IF EXISTS "CK_TransferDetails_UnitCost_NonNegative",
                    DROP CONSTRAINT IF EXISTS "FK_TransferDetails_BranchStocks_SourceBranchStockId",
                    DROP CONSTRAINT IF EXISTS "FK_TransferDetails_BranchStocks_DestinationBranchStockId";

                ALTER TABLE public."TransferDetails"
                    ADD CONSTRAINT "CK_TransferDetails_SentQty_Positive"
                        CHECK ("SentQuantity" > 0),
                    ADD CONSTRAINT "CK_TransferDetails_ReceivedQty_Range"
                        CHECK ("ReceivedQuantity" >= 0 AND "ReceivedQuantity" <= "SentQuantity"),
                    ADD CONSTRAINT "CK_TransferDetails_UnitCost_NonNegative"
                        CHECK ("UnitCost" >= 0),
                    ADD CONSTRAINT "FK_TransferDetails_BranchStocks_SourceBranchStockId"
                        FOREIGN KEY ("SourceBranchStockId") REFERENCES public."BranchStocks" ("Id") ON DELETE RESTRICT,
                    ADD CONSTRAINT "FK_TransferDetails_BranchStocks_DestinationBranchStockId"
                        FOREIGN KEY ("DestinationBranchStockId") REFERENCES public."BranchStocks" ("Id") ON DELETE RESTRICT;

                CREATE UNIQUE INDEX IF NOT EXISTS "UX_TransferDetails_Transfer_SourceStock"
                    ON public."TransferDetails" ("TenantId", "TransferID", "SourceBranchStockId")
                    WHERE "IsDeleted" = false;

                CREATE INDEX IF NOT EXISTS "IX_TransferDetails_SourceStock"
                    ON public."TransferDetails" ("TenantId", "SourceBranchStockId")
                    WHERE "IsDeleted" = false;

                CREATE INDEX IF NOT EXISTS "IX_TransferDetails_DestStock"
                    ON public."TransferDetails" ("TenantId", "DestinationBranchStockId")
                    WHERE "IsDeleted" = false AND "DestinationBranchStockId" IS NOT NULL;
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Restoring legacy Transfers/TransferRequests schema requires a database backup.");
}
