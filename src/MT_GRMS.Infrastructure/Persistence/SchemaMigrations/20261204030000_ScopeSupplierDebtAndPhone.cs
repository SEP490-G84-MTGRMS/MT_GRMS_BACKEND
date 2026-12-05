using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class ScopeSupplierDebtAndPhone : Migration
{
    public const string MigrationId = "20261204030000_ScopeSupplierDebtAndPhone";

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."SupplierDebtHistories" ADD COLUMN IF NOT EXISTS "BranchId" uuid NULL;
        UPDATE public."SupplierDebtHistories" h SET "BranchId" = g."BranchId"
        FROM public."GoodsReceipts" g WHERE h."GoodsReceiptId" = g."Id"
            AND h."TenantId" = g."TenantId" AND h."BranchId" IS NULL;
        -- Giao dịch không có phiếu nhập chỉ tự gán khi toàn bộ lịch sử cùng hồ sơ không dùng chéo chi nhánh.
        UPDATE public."SupplierDebtHistories" h SET "BranchId" = s."BranchId"
        FROM public."Suppliers" s WHERE h."SupplierId" = s."Id" AND h."TenantId" = s."TenantId"
            AND h."BranchId" IS NULL AND s."BranchId" IS NOT NULL
            AND NOT EXISTS (SELECT 1 FROM public."GoodsReceipts" g WHERE g."SupplierId" = s."Id"
                AND g."TenantId" = s."TenantId" AND g."BranchId" <> s."BranchId");
        CREATE INDEX IF NOT EXISTS "IX_SupplierDebtHistories_TenantId_BranchId_SupplierId"
            ON public."SupplierDebtHistories" ("TenantId", "BranchId", "SupplierId");
        -- Chuẩn hóa số để 090... và +8490... không tạo hai hồ sơ trong cùng chi nhánh.
        UPDATE public."Suppliers" SET "Phone" = CASE
            WHEN regexp_replace("Phone", '[[:space:].()-]', '', 'g') LIKE '+84%'
                THEN '0' || substring(regexp_replace("Phone", '[[:space:].()-]', '', 'g') FROM 4)
            ELSE regexp_replace("Phone", '[[:space:].()-]', '', 'g') END;
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_Suppliers_TenantId_BranchId_Phone_Active"
            ON public."Suppliers" ("TenantId", "BranchId", "Phone")
            WHERE NOT "IsDeleted" AND "BranchId" IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Restore supplier phone and branch allocations from backup.");
}
