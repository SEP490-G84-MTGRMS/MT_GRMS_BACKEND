using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Tái thiết kế phân hệ Thuế HKD &amp; Hóa đơn Điện tử siêu tối giản (chuẩn 3NF, PostgreSQL):
/// - Mở rộng 4 cột hồ sơ thuế trên Tenants, 1 cột loại trừ nội bộ TaxExcludeReason trên Orders.
/// - Tạo 2 bảng mới gọn nhẹ: EInvoices (mẫu 2 SePay) và TaxPeriodFilings (trạng thái nộp kỳ + khóa kỳ T1).
/// - Xóa bỏ bảng nặng cũ HouseholdTaxSnapshots, TaxFilingConfirmations và cột FK dư thừa trên ExpenseVouchers.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class MinimalTaxAndEInvoices : Migration
{
    public const string MigrationId = "20261206000000_MinimalTaxAndEInvoices";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."Tenants"
            ADD COLUMN IF NOT EXISTS "TaxAuthorityName" character varying(200) NULL,
            ADD COLUMN IF NOT EXISTS "TaxSignerName" character varying(150) NULL,
            ADD COLUMN IF NOT EXISTS "DefaultInvoiceSymbol" character varying(10) NULL,
            ADD COLUMN IF NOT EXISTS "TaxApprovedDate" date NULL;

        ALTER TABLE IF EXISTS public."Orders"
            ADD COLUMN IF NOT EXISTS "TaxExcludeReason" character varying(300) NULL;

        ALTER TABLE IF EXISTS public."ExpenseVouchers"
            DROP CONSTRAINT IF EXISTS "FK_ExpenseVouchers_HouseholdTaxSnapshots_HouseholdTaxSnapshotId";
        DROP INDEX IF EXISTS public."IX_ExpenseVouchers_HouseholdTaxSnapshotId";
        DROP INDEX IF EXISTS public."IX_ExpenseVouchers_TenantId_HouseholdTaxSnapshotId";
        ALTER TABLE IF EXISTS public."ExpenseVouchers"
            DROP COLUMN IF EXISTS "HouseholdTaxSnapshotId";

        DROP TABLE IF EXISTS public."TaxFilingConfirmations";
        DROP TABLE IF EXISTS public."HouseholdTaxSnapshots";

        CREATE TABLE IF NOT EXISTS public."TaxPeriodFilings" (
            "Id" uuid NOT NULL PRIMARY KEY,
            "TenantId" character varying(50) NOT NULL,
            "Year" integer NOT NULL,
            "Quarter" integer NOT NULL,
            "Status" character varying(30) NOT NULL DEFAULT 'Unsubmitted',
            "FiledAtUtc" timestamp without time zone NULL,
            "RowVersion" bytea NULL,
            "CreatedBy" uuid NULL,
            "CreatedAt" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
            "UpdatedAt" timestamp without time zone NULL,
            "IsDeleted" boolean NOT NULL DEFAULT false
        );

        CREATE UNIQUE INDEX IF NOT EXISTS "UX_TaxPeriodFilings_Tenant_Year_Quarter"
            ON public."TaxPeriodFilings" ("TenantId", "Year", "Quarter")
            WHERE NOT "IsDeleted";

        CREATE TABLE IF NOT EXISTS public."EInvoices" (
            "Id" uuid NOT NULL PRIMARY KEY,
            "TenantId" character varying(50) NOT NULL,
            "BranchId" uuid NOT NULL,
            "OrderId" uuid NULL,
            "OriginalInvoiceId" uuid NULL,
            "ReferenceCode" character varying(80) NOT NULL,
            "InvoiceSymbol" character varying(10) NOT NULL DEFAULT '2C26MMT',
            "InvoiceNumber" character varying(20) NULL,
            "InvoiceDate" date NOT NULL,
            "Nature" character varying(30) NOT NULL DEFAULT 'Original',
            "AdjustmentType" character varying(30) NULL,
            "Amount" decimal(18,2) NOT NULL DEFAULT 0,
            "VatTaxable" boolean NOT NULL DEFAULT true,
            "PaymentMethod" character varying(10) NOT NULL DEFAULT 'TM',
            "BuyerType" character varying(30) NOT NULL DEFAULT 'Personal',
            "BuyerName" character varying(200) NULL,
            "BuyerLegalName" character varying(200) NULL,
            "BuyerTaxCode" character varying(20) NULL,
            "BuyerNationalId" character varying(20) NULL,
            "BuyerAddress" character varying(400) NULL,
            "BuyerEmail" character varying(150) NULL,
            "BuyerPhone" character varying(20) NULL,
            "BuyerCode" character varying(50) NULL,
            "AdjustmentReason" character varying(500) NULL,
            "SubmissionStatus" character varying(30) NOT NULL DEFAULT 'Unsubmitted',
            "SubmittedAtUtc" timestamp without time zone NULL,
            "RowVersion" bytea NULL,
            "CreatedBy" uuid NULL,
            "CreatedAt" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
            "UpdatedAt" timestamp without time zone NULL,
            "IsDeleted" boolean NOT NULL DEFAULT false,
            CONSTRAINT "FK_EInvoices_Branches_BranchId" FOREIGN KEY ("BranchId") REFERENCES public."Branches" ("BranchID") ON DELETE RESTRICT,
            CONSTRAINT "FK_EInvoices_Orders_OrderId" FOREIGN KEY ("OrderId") REFERENCES public."Orders" ("OrderID") ON DELETE RESTRICT,
            CONSTRAINT "FK_EInvoices_EInvoices_OriginalInvoiceId" FOREIGN KEY ("OriginalInvoiceId") REFERENCES public."EInvoices" ("Id") ON DELETE RESTRICT
        );

        CREATE UNIQUE INDEX IF NOT EXISTS "UX_EInvoices_Tenant_ReferenceCode"
            ON public."EInvoices" ("TenantId", "ReferenceCode")
            WHERE NOT "IsDeleted";

        CREATE INDEX IF NOT EXISTS "IX_EInvoices_Tenant_OrderId"
            ON public."EInvoices" ("TenantId", "OrderId");

        CREATE UNIQUE INDEX IF NOT EXISTS "UX_EInvoices_Tenant_OrderId_Original"
            ON public."EInvoices" ("TenantId", "OrderId")
            WHERE "OrderId" IS NOT NULL AND "Nature" = 'Original' AND NOT "IsDeleted";

        CREATE INDEX IF NOT EXISTS "IX_EInvoices_Tenant_Date_Status"
            ON public."EInvoices" ("TenantId", "InvoiceDate", "SubmissionStatus");

        CREATE INDEX IF NOT EXISTS "IX_EInvoices_OriginalInvoiceId"
            ON public."EInvoices" ("OriginalInvoiceId");
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS public."EInvoices";
            DROP TABLE IF EXISTS public."TaxPeriodFilings";
            """);
    }
}
