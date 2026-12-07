using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Chuẩn hóa 2 bảng FinanceAccounts &amp; CashbookEntries theo thiết kế chốt 2 két (TILL/SAFE/BANK):
/// - Bỏ các cột dư thừa trên FinanceAccounts (SepayApiKeyEncrypted, SepayWebhookSecret, ActiveShiftId).
/// - Bỏ các cột dư thừa trên CashbookEntries (AuditHash, AuditSchemaVersion, FinancialNature, TaxTreatmentReason, AccountType).
/// - Bổ sung OperationId, ShiftId và metadata phiếu KiotViet (CategoryName, CounterpartyType, CounterpartyName).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class FinalizeTwoDrawersAndCashbookSchema : Migration
{
    public const string MigrationId = "20261204000000_FinalizeTwoDrawersAndCashbookSchema";

    public const string UpSql = """
        -- 1. Làm gọn bảng FinanceAccounts
        ALTER TABLE IF EXISTS public."FinanceAccounts"
            DROP COLUMN IF EXISTS "SepayApiKeyEncrypted",
            DROP COLUMN IF EXISTS "SepayWebhookSecret",
            DROP COLUMN IF EXISTS "ActiveShiftId";

        -- 2. Làm gọn và bổ sung cột nghiệp vụ mới trên bảng CashbookEntries
        ALTER TABLE IF EXISTS public."CashbookEntries"
            DROP COLUMN IF EXISTS "AuditHash",
            DROP COLUMN IF EXISTS "AuditSchemaVersion",
            DROP COLUMN IF EXISTS "FinancialNature",
            DROP COLUMN IF EXISTS "TaxTreatmentReason",
            DROP COLUMN IF EXISTS "AccountType";

        ALTER TABLE IF EXISTS public."CashbookEntries"
            ADD COLUMN IF NOT EXISTS "OperationId" uuid NULL,
            ADD COLUMN IF NOT EXISTS "ShiftId" uuid NULL,
            ADD COLUMN IF NOT EXISTS "CategoryName" character varying(120) NULL,
            ADD COLUMN IF NOT EXISTS "CounterpartyType" character varying(30) NULL,
            ADD COLUMN IF NOT EXISTS "CounterpartyName" character varying(200) NULL;

        -- 3. Tạo chỉ mục hỗ trợ truy vấn ca, nhóm chuyển tiền nguyên tử và tính duy nhất mã phiếu
        CREATE INDEX IF NOT EXISTS "IX_CashbookEntries_TenantId_ShiftId"
            ON public."CashbookEntries" ("TenantId", "ShiftId")
            WHERE "ShiftId" IS NOT NULL;

        CREATE UNIQUE INDEX IF NOT EXISTS "UX_CashbookEntries_OperationLeg"
            ON public."CashbookEntries" ("TenantId", "OperationId", "EntryType")
            WHERE "OperationId" IS NOT NULL AND NOT "IsDeleted";

        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM public."CashbookEntries"
                WHERE NOT "IsDeleted"
                GROUP BY "TenantId", "EntryCode"
                HAVING COUNT(*) > 1
            ) THEN
                CREATE UNIQUE INDEX IF NOT EXISTS "UX_CashbookEntries_Tenant_EntryCode"
                    ON public."CashbookEntries" ("TenantId", "EntryCode")
                    WHERE NOT "IsDeleted";
            END IF;
        END $$;

        -- 4. Ràng buộc an toàn toàn vẹn dữ liệu ở tầng PostgreSQL (NOT VALID giữ tương thích dữ liệu cũ)
        DO $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_FinanceAccounts_CashDrawerBranch') THEN
                ALTER TABLE public."FinanceAccounts"
                    ADD CONSTRAINT "CK_FinanceAccounts_CashDrawerBranch"
                    CHECK ("AccountType" NOT IN (1, 2) OR "BranchId" IS NOT NULL) NOT VALID;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_FinanceAccounts_NonNegativeCashBalance') THEN
                ALTER TABLE public."FinanceAccounts"
                    ADD CONSTRAINT "CK_FinanceAccounts_NonNegativeCashBalance"
                    CHECK ("AccountType" NOT IN (1, 2) OR "CurrentBalance" >= 0) NOT VALID;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_CashbookEntries_PositiveAmount') THEN
                ALTER TABLE public."CashbookEntries"
                    ADD CONSTRAINT "CK_CashbookEntries_PositiveAmount"
                    CHECK ("Amount" > 0) NOT VALID;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_CashbookEntries_FinanceAccounts_AccountId') THEN
                ALTER TABLE public."CashbookEntries"
                    ADD CONSTRAINT "FK_CashbookEntries_FinanceAccounts_AccountId"
                    FOREIGN KEY ("AccountId") REFERENCES public."FinanceAccounts" ("Id") ON DELETE RESTRICT NOT VALID;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_CashbookEntries_ShiftZReports_ShiftId') THEN
                ALTER TABLE public."CashbookEntries"
                    ADD CONSTRAINT "FK_CashbookEntries_ShiftZReports_ShiftId"
                    FOREIGN KEY ("ShiftId") REFERENCES public."ShiftZReports" ("Id") ON DELETE RESTRICT NOT VALID;
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("Khôi phục từ bản sao lưu database trước khi rollback schema Sổ quỹ hai két.");
    }
}
