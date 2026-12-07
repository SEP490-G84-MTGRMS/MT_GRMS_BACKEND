using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class RemoveObsoleteSupplierConfiguration : Migration
{
    public const string MigrationId = "20261203000000_RemoveObsoleteSupplierConfiguration";

    public const string UpSql = """
        DROP TABLE IF EXISTS public."SupplierReturnPolicyCategoryCostShares";
        DROP TABLE IF EXISTS public."SupplierReturnPolicies";
        DROP TABLE IF EXISTS public."SupplierBlackoutDates";
        DROP TABLE IF EXISTS public."SupplierProducts";
        DROP TABLE IF EXISTS public."SupplierBranch";
        DROP TABLE IF EXISTS public.supplier_branch_assignments;

        ALTER TABLE IF EXISTS public."Suppliers"
            DROP COLUMN IF EXISTS "CutoffDayOffset",
            DROP COLUMN IF EXISTS "CutoffTime",
            DROP COLUMN IF EXISTS "DeliveryWeekdaysMask",
            DROP COLUMN IF EXISTS "DeliveryDaysJson",
            DROP COLUMN IF EXISTS "MinOrderQuantity",
            DROP COLUMN IF EXISTS "AllowUrgent",
            DROP COLUMN IF EXISTS "UrgentLeadTimeHours",
            DROP COLUMN IF EXISTS "UrgentFeePercent",
            DROP COLUMN IF EXISTS "AllowStoreEdit",
            DROP COLUMN IF EXISTS "EditWindowType",
            DROP COLUMN IF EXISTS "HoursBeforeDelivery",
            DROP COLUMN IF EXISTS "HoursAfterOrder";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("Restore the supplier configuration tables and data from a database backup.");
    }
}
