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
        -- 1. Chuẩn hóa ngày ExpiryDate (cắt bỏ phần giờ) và gộp các dòng trùng (TenantId, BranchId, ProductId, ExpiryDate) trước khi đặt Unique Index
        DO $$
        DECLARE
            dup RECORD;
            keeper_id uuid;
            merged_qty numeric(18,3);
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'BranchStocks') THEN
                -- Với sản phẩm không quản lý theo lô, đưa ExpiryDate về NULL
                UPDATE public."BranchStocks" bs
                SET "ExpiryDate" = NULL
                FROM public."Products" p
                WHERE bs."ProductId" = p."Id"
                  AND NOT p."HasBatches"
                  AND bs."ExpiryDate" IS NOT NULL;

                -- Cắt bỏ phần giờ trên ExpiryDate
                UPDATE public."BranchStocks"
                SET "ExpiryDate" = date_trunc('day', "ExpiryDate")
                WHERE "ExpiryDate" IS NOT NULL
                  AND "ExpiryDate" <> date_trunc('day', "ExpiryDate");

                -- Chặn tồn âm trước khi cộng dồn
                UPDATE public."BranchStocks"
                SET "QuantityOnHand" = 0
                WHERE "QuantityOnHand" < 0;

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

                    -- Chuyển trỏ FK từ các dòng sắp xóa mềm sang keeper_id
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
                END;
            END IF;
        END $$;

        -- 2. Gỡ index/FK cũ và xóa các cột thừa trên BranchStocks
        DROP INDEX IF EXISTS public."IX_BranchStocks_TenantId_BranchId_ProductId_SupplierId_BatchCo~";
        DROP INDEX IF EXISTS public."IX_BranchStocks_TenantId_BranchId_ProductId_SupplierId_BatchCode_ExpiryDate";
        DROP INDEX IF EXISTS public."IX_BranchStocks_SupplierId";
        ALTER TABLE IF EXISTS public."BranchStocks" DROP CONSTRAINT IF EXISTS "FK_BranchStocks_Suppliers_SupplierId";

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

        -- 3. Tạo Unique Index mới (NULLS NOT DISTINCT) + Indexes + Check Constraints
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

        -- 4. View tổng hợp tồn kho tất cả các lô theo từng sản phẩm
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
