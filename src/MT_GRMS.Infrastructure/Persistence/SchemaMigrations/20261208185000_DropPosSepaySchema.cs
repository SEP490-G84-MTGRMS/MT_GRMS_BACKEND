using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Gỡ bỏ bảng và cột cấu hình SePay của luồng bán hàng POS / cửa hàng
/// (giữ nguyên bảng WalletTransactions cho luồng nạp ví SaaS nền tảng).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class DropPosSepaySchema : Migration
{
    public const string MigrationId = "20261208185000_DropPosSepaySchema";

    public const string UpSql = """
        DROP TABLE IF EXISTS public."PaymentTransactions" CASCADE;

        ALTER TABLE IF EXISTS public."FinanceAccounts"
            DROP COLUMN IF EXISTS "SepayConnectionStatus",
            DROP COLUMN IF EXISTS "SepayLastVerifiedAtUtc",
            DROP COLUMN IF EXISTS "SepayLastError";

        ALTER TABLE IF EXISTS public."Tenants"
            DROP COLUMN IF EXISTS "SepayApiKeyEncrypted",
            DROP COLUMN IF EXISTS "SepayWebhookSecret",
            DROP COLUMN IF EXISTS "IsSepayEnabled";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."FinanceAccounts"
                ADD COLUMN IF NOT EXISTS "SepayConnectionStatus" character varying(30) NOT NULL DEFAULT 'NotConfigured',
                ADD COLUMN IF NOT EXISTS "SepayLastVerifiedAtUtc" timestamp with time zone NULL,
                ADD COLUMN IF NOT EXISTS "SepayLastError" character varying(500) NULL;

            ALTER TABLE IF EXISTS public."Tenants"
                ADD COLUMN IF NOT EXISTS "SepayApiKeyEncrypted" character varying(4000) NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS "SepayWebhookSecret" character varying(200) NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS "IsSepayEnabled" boolean NOT NULL DEFAULT false;

            CREATE TABLE IF NOT EXISTS public."PaymentTransactions" (
                "Id" uuid NOT NULL PRIMARY KEY,
                "TenantId" character varying(50) NOT NULL,
                "OrderId" uuid NULL,
                "BranchId" uuid NULL,
                "FinanceAccountId" uuid NULL,
                "BankTransactionId" character varying(100) NOT NULL DEFAULT '',
                "Gateway" character varying(50) NOT NULL DEFAULT '',
                "AmountIn" numeric(18,2) NOT NULL DEFAULT 0,
                "Accumulated" numeric(18,2) NULL,
                "TransactionContent" character varying(500) NOT NULL DEFAULT '',
                "ReferenceNumber" character varying(100) NULL,
                "TransactionDate" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                "VerifiedBySepayApi" boolean NOT NULL DEFAULT false,
                "RawPayloadJson" text NULL,
                "CreatedBy" uuid NULL,
                "CreatedAt" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                "UpdatedAt" timestamp without time zone NULL,
                "IsDeleted" boolean NOT NULL DEFAULT false
            );
            """);
    }
}
