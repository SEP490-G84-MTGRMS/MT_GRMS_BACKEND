using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class EnhanceAuditLogsForActivityTracking : Migration
{
    public const string MigrationId = "20261208001000_EnhanceAuditLogsForActivityTracking";

    public const string UpSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'AuditLogs') THEN
                ALTER TABLE public."AuditLogs"
                    ADD COLUMN IF NOT EXISTS "BranchID" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "Module" character varying(50) NOT NULL DEFAULT 'SYSTEM',
                    ADD COLUMN IF NOT EXISTS "Scope" character varying(20) NOT NULL DEFAULT 'TENANT',
                    ADD COLUMN IF NOT EXISTS "Description" character varying(500) NULL;

                ALTER TABLE public."AuditLogs"
                    ALTER COLUMN "ActorName" TYPE character varying(150),
                    ALTER COLUMN "ActionType" TYPE character varying(100),
                    ALTER COLUMN "TargetEntity" TYPE character varying(100),
                    ALTER COLUMN "TargetID" TYPE character varying(100),
                    ALTER COLUMN "IpAddress" TYPE character varying(100),
                    ALTER COLUMN "UserAgent" TYPE character varying(500);

                UPDATE public."AuditLogs"
                SET "Scope" = 'PLATFORM',
                    "Module" = CASE
                        WHEN "ActionType" IN ('TENANT_CREATED', 'TENANT_REGISTERED', 'TRIAL_ACTIVATED') THEN 'TENANT'
                        ELSE 'SYSTEM'
                    END
                WHERE ("ActorRole" = 'ADMIN' OR "ActionType" IN ('TENANT_CREATED', 'TENANT_REGISTERED', 'TRIAL_ACTIVATED'))
                  AND "Module" = 'SYSTEM';

                IF NOT EXISTS (
                    SELECT 1 FROM information_schema.table_constraints
                    WHERE constraint_name = 'FK_AuditLogs_Branches_BranchID'
                      AND table_name = 'AuditLogs'
                ) THEN
                    ALTER TABLE public."AuditLogs"
                        ADD CONSTRAINT "FK_AuditLogs_Branches_BranchID"
                        FOREIGN KEY ("BranchID") REFERENCES public."Branches" ("BranchID") ON DELETE SET NULL;
                END IF;

                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_TenantID_CreatedAt"
                    ON public."AuditLogs" ("TenantID", "CreatedAt");

                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_TenantID_BranchID_CreatedAt"
                    ON public."AuditLogs" ("TenantID", "BranchID", "CreatedAt");

                CREATE INDEX IF NOT EXISTS "IX_AuditLogs_Scope_CreatedAt"
                    ON public."AuditLogs" ("Scope", "CreatedAt");
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Downgrading AuditLogs schema is not supported.");
}
