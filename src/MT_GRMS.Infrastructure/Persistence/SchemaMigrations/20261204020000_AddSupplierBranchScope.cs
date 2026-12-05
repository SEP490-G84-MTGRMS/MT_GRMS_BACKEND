using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class AddSupplierBranchScope : Migration
{
    public const string MigrationId = "20261204020000_AddSupplierBranchScope";

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Suppliers" ADD COLUMN IF NOT EXISTS "BranchId" uuid NULL;
        -- Chỉ tự gán khi lịch sử chỉ ra duy nhất một chi nhánh cùng tenant.
        UPDATE public."Suppliers" s SET "BranchId" = candidate.branch_id
        FROM (
            SELECT g."SupplierId", g."TenantId", (array_agg(DISTINCT g."BranchId"))[1] AS branch_id
            FROM public."GoodsReceipts" g
            JOIN public."Branches" b ON b."BranchID" = g."BranchId" AND b."TenantID" = g."TenantId"
            GROUP BY g."SupplierId", g."TenantId"
            HAVING COUNT(DISTINCT g."BranchId") = 1
        ) candidate
        WHERE s."Id" = candidate."SupplierId" AND s."TenantId" = candidate."TenantId" AND s."BranchId" IS NULL;
        -- Tenant chỉ có một chi nhánh: hồ sơ chưa có lịch sử cũng được gán an toàn.
        UPDATE public."Suppliers" s SET "BranchId" = candidate.branch_id
        FROM (
            SELECT b."TenantID" AS "TenantId", (array_agg(b."BranchID"))[1] AS branch_id
            FROM public."Branches" b WHERE NOT b."IsDeleted"
            GROUP BY b."TenantID" HAVING COUNT(*) = 1
        ) candidate
        WHERE s."TenantId" = candidate."TenantId" AND s."BranchId" IS NULL
          AND NOT EXISTS (SELECT 1 FROM public."GoodsReceipts" g WHERE g."SupplierId" = s."Id" AND g."TenantId" = s."TenantId");
        CREATE INDEX IF NOT EXISTS "IX_Suppliers_TenantId_BranchId" ON public."Suppliers" ("TenantId", "BranchId");
        DO $$ BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_Suppliers_Branches_BranchId') THEN
                ALTER TABLE public."Suppliers" ADD CONSTRAINT "FK_Suppliers_Branches_BranchId"
                    FOREIGN KEY ("BranchId") REFERENCES public."Branches" ("BranchID") ON DELETE RESTRICT;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE public.\"Suppliers\" DROP COLUMN IF EXISTS \"BranchId\";");
}
