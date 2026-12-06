using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class SimplifyStocktakeSchema : Migration
{
    public const string MigrationId = "20261206170000_SimplifyStocktakeSchema";

    public const string UpSql = """
        -- 1. Đổi tên bảng cũ StocktakeLines -> StocktakeDetails nếu tồn tại
        DO $$
        BEGIN
            IF to_regclass('public."StocktakeLines"') IS NOT NULL
               AND to_regclass('public."StocktakeDetails"') IS NULL THEN
                ALTER TABLE public."StocktakeLines" RENAME TO "StocktakeDetails";
            END IF;
        END $$;

        -- 2. Đồng bộ bảng Stocktakes: thêm CompletedAt, chuẩn hóa Status về DRAFT / COMPLETED và bỏ các cột duyệt
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'Stocktakes') THEN
                ALTER TABLE public."Stocktakes"
                    ADD COLUMN IF NOT EXISTS "CompletedAt" timestamp with time zone NULL;

                -- Chuyển dữ liệu APPROVED cũ -> COMPLETED và giữ mốc thời gian hoàn thành
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'Stocktakes' AND column_name = 'ReviewedAt'
                ) THEN
                    UPDATE public."Stocktakes"
                    SET "CompletedAt" = COALESCE("CompletedAt", "ReviewedAt", "UpdatedAt", "CreatedAt"),
                        "Status" = 'COMPLETED'
                    WHERE "Status" IN ('APPROVED', 'COMPLETED');
                ELSE
                    UPDATE public."Stocktakes"
                    SET "CompletedAt" = COALESCE("CompletedAt", "UpdatedAt", "CreatedAt"),
                        "Status" = 'COMPLETED'
                    WHERE "Status" IN ('APPROVED', 'COMPLETED');
                END IF;

                -- Đưa các trạng thái chờ duyệt / từ chối / kiểm lại cũ về DRAFT để phù hợp vòng đời 2 trạng thái
                UPDATE public."Stocktakes"
                SET "Status" = 'DRAFT'
                WHERE "Status" NOT IN ('DRAFT', 'COMPLETED');

                ALTER TABLE public."Stocktakes"
                    DROP COLUMN IF EXISTS "SubmittedAt",
                    DROP COLUMN IF EXISTS "ReviewedByUserId",
                    DROP COLUMN IF EXISTS "ReviewedByName",
                    DROP COLUMN IF EXISTS "ReviewedAt",
                    DROP COLUMN IF EXISTS "ReviewNote";
            END IF;
        END $$;

        -- 3. Tối giản bảng StocktakeDetails: chỉ giữ tồn hệ thống, tồn thực tế, chênh lệch và thông tin lô cơ bản
        ALTER TABLE IF EXISTS public."StocktakeDetails"
            DROP COLUMN IF EXISTS "ManufactureDate",
            DROP COLUMN IF EXISTS "GoodQty",
            DROP COLUMN IF EXISTS "DefectiveQty",
            DROP COLUMN IF EXISTS "DamagedQty",
            DROP COLUMN IF EXISTS "NearExpiryQty",
            DROP COLUMN IF EXISTS "ExpiredQty",
            DROP COLUMN IF EXISTS "DefectiveReasonCode",
            DROP COLUMN IF EXISTS "NearExpiryAction",
            DROP COLUMN IF EXISTS "DamagedAction",
            DROP COLUMN IF EXISTS "ExpiredAction",
            DROP COLUMN IF EXISTS "ReturnedQty",
            DROP COLUMN IF EXISTS "OriginalGrnId",
            DROP COLUMN IF EXISTS "OriginalGrnLineId",
            DROP COLUMN IF EXISTS "OriginalGrnCode",
            DROP COLUMN IF EXISTS "SupplierId",
            DROP COLUMN IF EXISTS "EvidenceUrl";
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Khôi phục cấu trúc Stocktakes/StocktakeDetails cũ cần thực hiện từ bản sao lưu cơ sở dữ liệu.");
}
