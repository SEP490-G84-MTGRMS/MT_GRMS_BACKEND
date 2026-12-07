using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class SyncCleanGoodsReceiptSchema : Migration
{
    public const string MigrationId = "20261205193000_SyncCleanGoodsReceiptSchema";

    public const string UpSql = """
        -- 1. Đồng bộ bảng GoodsReceipts cũ sang schema mới trên nhánh dev (bổ sung cột mới trước khi backfill dữ liệu)
        ALTER TABLE IF EXISTS public."GoodsReceipts"
            ADD COLUMN IF NOT EXISTS "SupplierExpenseAmount" numeric(18,2) NOT NULL DEFAULT 0.00,
            ADD COLUMN IF NOT EXISTS "PaidAmount" numeric(18,2) NOT NULL DEFAULT 0.00,
            ADD COLUMN IF NOT EXISTS "PaymentMethod" character varying(30) NULL,
            ADD COLUMN IF NOT EXISTS "Note" character varying(1000) NULL,
            ADD COLUMN IF NOT EXISTS "CancelledByUserId" character varying(50) NULL,
            ADD COLUMN IF NOT EXISTS "CancelledAtUtc" timestamp without time zone NULL,
            ADD COLUMN IF NOT EXISTS "CancellationReason" character varying(500) NULL;

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'GoodsReceipts') THEN
                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'GoodsReceipts' AND column_name = 'RejectedByUserId') THEN
                    UPDATE public."GoodsReceipts"
                    SET "CancelledByUserId" = COALESCE("CancelledByUserId", "RejectedByUserId"),
                        "CancelledAtUtc" = COALESCE("CancelledAtUtc", "RejectedAtUtc"),
                        "CancellationReason" = COALESCE("CancellationReason", "RejectionReason")
                    WHERE "Status" = 'CANCELLED';
                END IF;
            END IF;
        END $$;

        ALTER TABLE IF EXISTS public."GoodsReceipts"
            DROP CONSTRAINT IF EXISTS "FK_GoodsReceipts_PurchaseOrders_PurchaseOrderId",
            DROP CONSTRAINT IF EXISTS "FK_GoodsReceipts_Users_ConfirmedByUserId",
            DROP CONSTRAINT IF EXISTS "FK_GoodsReceipts_Users_ReceiverUserId",
            DROP CONSTRAINT IF EXISTS "FK_GoodsReceipts_Users_RejectedByUserId";

        DROP INDEX IF EXISTS public."IX_GoodsReceipts_ConfirmedByUserId";
        DROP INDEX IF EXISTS public."IX_GoodsReceipts_PurchaseOrderId";
        DROP INDEX IF EXISTS public."IX_GoodsReceipts_ReceiverUserId";
        DROP INDEX IF EXISTS public."IX_GoodsReceipts_RejectedByUserId";

        ALTER TABLE IF EXISTS public."GoodsReceipts"
            ALTER COLUMN "PaymentMethod" DROP NOT NULL,
            ALTER COLUMN "PaymentMethod" DROP DEFAULT,
            ALTER COLUMN "PaymentMethod" TYPE character varying(30),
            ALTER COLUMN "Note" TYPE character varying(1000);

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'GoodsReceipts') THEN
                UPDATE public."GoodsReceipts"
                SET "PaymentMethod" = NULL
                WHERE "PaidAmount" = 0 OR UPPER(COALESCE("PaymentMethod", '')) = 'AP';
            END IF;
        END $$;

        ALTER TABLE IF EXISTS public."GoodsReceipts"
            DROP COLUMN IF EXISTS "PurchaseOrderId",
            DROP COLUMN IF EXISTS "ReceivedAtUtc",
            DROP COLUMN IF EXISTS "ReceiverUserId",
            DROP COLUMN IF EXISTS "ConfirmedByUserId",
            DROP COLUMN IF EXISTS "ConfirmedAtUtc",
            DROP COLUMN IF EXISTS "RejectedByUserId",
            DROP COLUMN IF EXISTS "RejectedAtUtc",
            DROP COLUMN IF EXISTS "RejectionReason",
            DROP COLUMN IF EXISTS "VatPercent",
            DROP COLUMN IF EXISTS "VatAmount",
            DROP COLUMN IF EXISTS "PaymentDueDate",
            DROP COLUMN IF EXISTS "CreateApOnConfirm",
            DROP COLUMN IF EXISTS "AttachmentUrlsJson";

        -- 2. Đồng bộ bảng GoodsReceiptDetails cũ sang schema mới (bổ sung cột mới trước khi backfill ReceivedQty từ AcceptedQty)
        ALTER TABLE IF EXISTS public."GoodsReceiptDetails"
            ADD COLUMN IF NOT EXISTS "UnitId" uuid NULL,
            ADD COLUMN IF NOT EXISTS "UnitName" character varying(50) NOT NULL DEFAULT '',
            ADD COLUMN IF NOT EXISTS "ConversionRate" numeric(18,4) NOT NULL DEFAULT 1.0000,
            ADD COLUMN IF NOT EXISTS "ReceivedQty" numeric(18,3) NOT NULL DEFAULT 0.000,
            ADD COLUMN IF NOT EXISTS "DiscountAmount" numeric(18,2) NOT NULL DEFAULT 0.00,
            ADD COLUMN IF NOT EXISTS "PurchaseUnitCost" numeric(18,4) NOT NULL DEFAULT 0.0000,
            ADD COLUMN IF NOT EXISTS "Note" character varying(500) NULL;

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'GoodsReceiptDetails') THEN
                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'GoodsReceiptDetails' AND column_name = 'AcceptedQty') THEN
                    UPDATE public."GoodsReceiptDetails"
                    SET "ReceivedQty" = "AcceptedQty"
                    WHERE "ReceivedQty" = 0 AND "AcceptedQty" > 0;
                END IF;

                UPDATE public."GoodsReceiptDetails"
                SET "ConversionRate" = 1.0000
                WHERE "ConversionRate" <= 0;
            END IF;
        END $$;

        ALTER TABLE IF EXISTS public."GoodsReceiptDetails"
            DROP CONSTRAINT IF EXISTS "FK_GoodsReceiptLines_PurchaseOrderDetails_PurchaseOrderDetailId";

        DROP INDEX IF EXISTS public."IX_GoodsReceiptLines_PurchaseOrderDetailId";

        ALTER TABLE IF EXISTS public."GoodsReceiptDetails"
            ALTER COLUMN "ConversionRate" SET DEFAULT 1.0000,
            ALTER COLUMN "PurchaseUnitCost" TYPE numeric(18,4),
            ALTER COLUMN "Note" TYPE character varying(500);

        ALTER TABLE IF EXISTS public."GoodsReceiptDetails"
            DROP COLUMN IF EXISTS "PurchaseOrderDetailId",
            DROP COLUMN IF EXISTS "OrderedQty",
            DROP COLUMN IF EXISTS "DeliveredQty",
            DROP COLUMN IF EXISTS "AcceptedQty",
            DROP COLUMN IF EXISTS "RejectedQty",
            DROP COLUMN IF EXISTS "ManufactureDate",
            DROP COLUMN IF EXISTS "DiscountAllocated",
            DROP COLUMN IF EXISTS "VatAllocated",
            DROP COLUMN IF EXISTS "RemainOption",
            DROP COLUMN IF EXISTS "QualityStatus",
            DROP COLUMN IF EXISTS "RejectionReason";
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Khôi phục các cột cũ của GoodsReceipts/GoodsReceiptDetails cần thực hiện từ bản sao lưu cơ sở dữ liệu.");
}
