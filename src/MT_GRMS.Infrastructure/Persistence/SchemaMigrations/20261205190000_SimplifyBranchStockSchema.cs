using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class SimplifyBranchStockSchema : Migration
{
    public const string MigrationId = "20261205190000_SimplifyBranchStockSchema";

    public const string UpSql = """
        -- 1. Gỡ các index/FK cũ trên BranchStocks TRƯỚC khi chuẩn hóa & gộp dòng để tránh đụng Unique Constraint cũ
        DROP INDEX IF EXISTS public."IX_BranchStocks_TenantId_BranchId_ProductId_SupplierId_BatchCo~";
        DROP INDEX IF EXISTS public."IX_BranchStocks_TenantId_BranchId_ProductId_SupplierId_BatchCode_ExpiryDate";
        DROP INDEX IF EXISTS public."IX_BranchStocks_SupplierId";
        DROP INDEX IF EXISTS public."UX_BranchStocks_UniqueLot";
        ALTER TABLE IF EXISTS public."BranchStocks" DROP CONSTRAINT IF EXISTS "FK_BranchStocks_Suppliers_SupplierId";

        -- 2. Chuẩn hóa ExpiryDate (cắt giờ), gộp các dòng trùng (TenantId, BranchId, ProductId, ExpiryDate), và chuẩn hóa BatchCode (HSD / UID)
        DO $$
        DECLARE
            dup RECORD;
            keeper_id uuid;
            merged_qty numeric(18,3);
            has_grn_details boolean;
            has_stocktake_details boolean;
            has_transfer_details boolean;
            has_order_details_batch boolean;
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'BranchStocks') THEN
                -- Với sản phẩm không quản lý theo lô, đưa ExpiryDate về NULL (PK của Products là "ProductID")
                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Products' AND column_name = 'ProductID') THEN
                    UPDATE public."BranchStocks" bs
                    SET "ExpiryDate" = NULL
                    FROM public."Products" p
                    WHERE bs."ProductId" = p."ProductID"
                      AND NOT p."HasBatches"
                      AND bs."ExpiryDate" IS NOT NULL;
                END IF;

                -- Cắt bỏ phần giờ trên ExpiryDate
                UPDATE public."BranchStocks"
                SET "ExpiryDate" = date_trunc('day', "ExpiryDate")
                WHERE "ExpiryDate" IS NOT NULL
                  AND "ExpiryDate" <> date_trunc('day', "ExpiryDate");

                -- Chặn tồn âm trước khi cộng dồn
                UPDATE public."BranchStocks"
                SET "QuantityOnHand" = 0
                WHERE "QuantityOnHand" < 0;

                SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'GoodsReceiptDetails' AND column_name = 'BranchStockId'
                ) INTO has_grn_details;

                SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'StocktakeDetails' AND column_name = 'BranchStockId'
                ) INTO has_stocktake_details;

                SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'TransferDetails' AND column_name = 'BranchStockId'
                ) INTO has_transfer_details;

                SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'OrderDetails' AND column_name = 'BatchID'
                ) INTO has_order_details_batch;

                -- Gộp các dòng trùng (TenantId, BranchId, ProductId, ExpiryDate) còn active
                FOR dup IN
                    SELECT "TenantId", "BranchId", "ProductId", "ExpiryDate"
                    FROM public."BranchStocks"
                    WHERE NOT "IsDeleted"
                    GROUP BY "TenantId", "BranchId", "ProductId", "ExpiryDate"
                    HAVING COUNT(*) > 1
                LOOP
                    SELECT "Id" INTO keeper_id
                    FROM public."BranchStocks"
                    WHERE NOT "IsDeleted"
                      AND "TenantId" = dup."TenantId"
                      AND "BranchId" = dup."BranchId"
                      AND "ProductId" = dup."ProductId"
                      AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate"
                    ORDER BY "QuantityOnHand" DESC, "CreatedAt" ASC, "Id" ASC
                    LIMIT 1;

                    SELECT COALESCE(SUM("QuantityOnHand"), 0) INTO merged_qty
                    FROM public."BranchStocks"
                    WHERE NOT "IsDeleted"
                      AND "TenantId" = dup."TenantId"
                      AND "BranchId" = dup."BranchId"
                      AND "ProductId" = dup."ProductId"
                      AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate";

                    -- Chuyển trỏ FK/tham chiếu từ các dòng sắp xóa mềm sang keeper_id
                    IF has_grn_details THEN
                        UPDATE public."GoodsReceiptDetails"
                        SET "BranchStockId" = keeper_id
                        WHERE "BranchStockId" IN (
                            SELECT "Id" FROM public."BranchStocks"
                            WHERE NOT "IsDeleted"
                              AND "Id" <> keeper_id
                              AND "TenantId" = dup."TenantId"
                              AND "BranchId" = dup."BranchId"
                              AND "ProductId" = dup."ProductId"
                              AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate"
                        );
                    END IF;

                    IF has_stocktake_details THEN
                        UPDATE public."StocktakeDetails"
                        SET "BranchStockId" = keeper_id
                        WHERE "BranchStockId" IN (
                            SELECT "Id" FROM public."BranchStocks"
                            WHERE NOT "IsDeleted"
                              AND "Id" <> keeper_id
                              AND "TenantId" = dup."TenantId"
                              AND "BranchId" = dup."BranchId"
                              AND "ProductId" = dup."ProductId"
                              AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate"
                        );
                    END IF;

                    IF has_transfer_details THEN
                        UPDATE public."TransferDetails"
                        SET "BranchStockId" = keeper_id
                        WHERE "BranchStockId" IN (
                            SELECT "Id" FROM public."BranchStocks"
                            WHERE NOT "IsDeleted"
                              AND "Id" <> keeper_id
                              AND "TenantId" = dup."TenantId"
                              AND "BranchId" = dup."BranchId"
                              AND "ProductId" = dup."ProductId"
                              AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate"
                        );
                    END IF;

                    IF has_order_details_batch THEN
                        UPDATE public."OrderDetails"
                        SET "BatchID" = keeper_id
                        WHERE "BatchID" IN (
                            SELECT "Id" FROM public."BranchStocks"
                            WHERE NOT "IsDeleted"
                              AND "Id" <> keeper_id
                              AND "TenantId" = dup."TenantId"
                              AND "BranchId" = dup."BranchId"
                              AND "ProductId" = dup."ProductId"
                              AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate"
                        );
                    END IF;

                    UPDATE public."BranchStocks"
                    SET "QuantityOnHand" = merged_qty,
                        "UpdatedAt" = NOW()
                    WHERE "Id" = keeper_id;

                    UPDATE public."BranchStocks"
                    SET "IsDeleted" = true,
                        "QuantityOnHand" = 0,
                        "UpdatedAt" = NOW()
                    WHERE NOT "IsDeleted"
                      AND "Id" <> keeper_id
                      AND "TenantId" = dup."TenantId"
                      AND "BranchId" = dup."BranchId"
                      AND "ProductId" = dup."ProductId"
                      AND "ExpiryDate" IS NOT DISTINCT FROM dup."ExpiryDate";
                END LOOP;

                -- Chuẩn hóa BatchCode: theo HSD (yyyyMMdd) nếu có ExpiryDate, ngược lại dùng UID (Id không dấu gạch)
                UPDATE public."BranchStocks"
                SET "BatchCode" = CASE
                    WHEN "ExpiryDate" IS NOT NULL THEN to_char("ExpiryDate", 'YYYYMMDD')
                    ELSE replace("Id"::text, '-', '')
                END
                WHERE "BatchCode" IS NULL
                   OR "BatchCode" <> CASE
                       WHEN "ExpiryDate" IS NOT NULL THEN to_char("ExpiryDate", 'YYYYMMDD')
                       ELSE replace("Id"::text, '-', '')
                   END;
            END IF;
        END $$;

        -- 3. Khóa độ dài/NOT NULL cho BatchCode và xóa các cột thừa trên BranchStocks
        ALTER TABLE IF EXISTS public."BranchStocks"
            ALTER COLUMN "BatchCode" TYPE character varying(64),
            ALTER COLUMN "BatchCode" SET NOT NULL;

        ALTER TABLE IF EXISTS public."BranchStocks"
            DROP COLUMN IF EXISTS "SupplierId",
            DROP COLUMN IF EXISTS "ManufactureDate",
            DROP COLUMN IF EXISTS "QuantityReserved",
            DROP COLUMN IF EXISTS "QuantityQuarantined",
            DROP COLUMN IF EXISTS "LandedCostPerUnit",
            DROP COLUMN IF EXISTS "RetailPrice",
            DROP COLUMN IF EXISTS "Status",
            DROP COLUMN IF EXISTS "ShelfLocation",
            DROP COLUMN IF EXISTS "ZoneArea";

        -- 4. Tạo Unique Index mới (NULLS NOT DISTINCT) + Indexes + Check Constraints
        CREATE UNIQUE INDEX IF NOT EXISTS "UX_BranchStocks_UniqueLot"
            ON public."BranchStocks" ("TenantId", "BranchId", "ProductId", "ExpiryDate")
            NULLS NOT DISTINCT
            WHERE "IsDeleted" = false;

        CREATE INDEX IF NOT EXISTS "IX_BranchStocks_BatchCode"
            ON public."BranchStocks" ("TenantId", "BranchId", "BatchCode");

        CREATE INDEX IF NOT EXISTS "IX_BranchStocks_FefoLookup"
            ON public."BranchStocks" ("TenantId", "BranchId", "ProductId", "ExpiryDate" ASC NULLS LAST)
            WHERE "IsDeleted" = false AND "QuantityOnHand" > 0;

        ALTER TABLE IF EXISTS public."BranchStocks"
            DROP CONSTRAINT IF EXISTS "CK_BranchStocks_QuantityOnHand_NonNegative",
            DROP CONSTRAINT IF EXISTS "CK_BranchStocks_FefoDiscountPercent_Range";

        ALTER TABLE IF EXISTS public."BranchStocks"
            ADD CONSTRAINT "CK_BranchStocks_QuantityOnHand_NonNegative"
                CHECK ("QuantityOnHand" >= 0),
            ADD CONSTRAINT "CK_BranchStocks_FefoDiscountPercent_Range"
                CHECK ("FefoDiscountPercent" >= 0 AND "FefoDiscountPercent" <= 90);

        -- 5. View tổng hợp tồn kho tất cả các lô theo từng sản phẩm
        CREATE OR REPLACE VIEW public."v_ProductStockSummary" AS
        SELECT
            bs."TenantId",
            bs."BranchId",
            bs."ProductId",
            COUNT(*) FILTER (WHERE bs."QuantityOnHand" > 0) AS "ActiveBatchCount",
            COALESCE(SUM(bs."QuantityOnHand"), 0)           AS "TotalOnHand",
            COALESCE(SUM(
                CASE
                    WHEN bs."ExpiryDate" IS NOT NULL
                         AND bs."ExpiryDate"::date < (CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
                    THEN bs."QuantityOnHand"
                    ELSE 0
                END
            ), 0)                                           AS "TotalExpired",
            COALESCE(SUM(
                CASE
                    WHEN bs."ExpiryDate" IS NOT NULL
                         AND bs."ExpiryDate"::date < (CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
                    THEN 0
                    ELSE bs."QuantityOnHand"
                END
            ), 0)                                           AS "TotalSellable",
            MIN(bs."ExpiryDate") FILTER (WHERE bs."QuantityOnHand" > 0) AS "NearestExpiryDate"
        FROM public."BranchStocks" bs
        WHERE NOT bs."IsDeleted"
        GROUP BY bs."TenantId", bs."BranchId", bs."ProductId";
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Khôi phục cấu trúc BranchStocks cũ cần thực hiện từ bản sao lưu cơ sở dữ liệu.");
}
