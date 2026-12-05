using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class MergeEmployeeAllowancesIntoEmployee : Migration
{
    public const string MigrationId = "20261205093000_MergeEmployeeAllowancesIntoEmployee";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE public."Employees"
                ADD COLUMN IF NOT EXISTS "AllowancesJson" text NULL;

            DO $$
            BEGIN
                IF to_regclass('public."EmployeeAllowances"') IS NOT NULL THEN
                    UPDATE public."Employees" AS e
                    SET "AllowancesJson" = agg."AllowancesJson"
                    FROM (
                        SELECT
                            ea."EmployeeID",
                            json_agg(
                                json_build_object(
                                    'id', ea."AllowanceID",
                                    'name', ea."Name",
                                    'amount', ea."Amount"
                                )
                            )::text AS "AllowancesJson"
                        FROM public."EmployeeAllowances" AS ea
                        WHERE NOT ea."IsDeleted"
                        GROUP BY ea."EmployeeID"
                    ) AS agg
                    WHERE e."EmployeeID" = agg."EmployeeID"
                      AND (e."AllowancesJson" IS NULL OR btrim(e."AllowancesJson") = '');

                    DROP TABLE IF EXISTS public."EmployeeAllowances";
                END IF;
            END
            $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE IF NOT EXISTS public."EmployeeAllowances" (
                "AllowanceID" uuid NOT NULL PRIMARY KEY,
                "TenantID" character varying(50) NOT NULL,
                "EmployeeID" uuid NOT NULL,
                "Name" character varying(100) NOT NULL,
                "Amount" numeric(18,2) NOT NULL DEFAULT 0.00,
                "CreatedAt" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                "UpdatedAt" timestamp without time zone,
                "IsDeleted" boolean NOT NULL DEFAULT false,
                "CreatedBy" uuid
            );

            ALTER TABLE public."Employees"
                DROP COLUMN IF EXISTS "AllowancesJson";
            """);
    }
}
