using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common.Services;
using MT_GRMS.Application.PurchaseOrders;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace MT_GRMS.Infrastructure.Persistence;

/// <summary>
/// Lớp hỗ trợ Code-First: Tự động khởi tạo cấu trúc CSDL và nạp dữ liệu mẫu ban đầu (Seed Data).
/// </summary>
public static class DbInitializer
{
    /// <summary>
    /// Fast startup schema synchronization that applies pending idempotent migrations
    /// and reconciles missing EF Core model tables/columns without running full legacy seed loops.
    /// </summary>
    public static async Task ApplyLocalSchemaRepairsAsync(AppDbContext context, ILogger? logger = null)
    {
        if (!context.Database.IsNpgsql()) return;

        var sw = Stopwatch.StartNew();
        var hasTenantsTable = await context.Database.SqlQueryRaw<bool>(
            @"SELECT to_regclass('public.""Tenants""') IS NOT NULL AS ""Value""").SingleAsync();
        if (!hasTenantsTable)
        {
            var schema = context.Database.GenerateCreateScript();
            await context.Database.ExecuteSqlRawAsync(schema.Replace("{", "{{").Replace("}", "}}"));
        }
        await context.Database.ExecuteSqlRawAsync(Migrations.AddOrderDetailStockAllocations.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddExpenseVoucherDueDate.UpSql);
        await context.Database.ExecuteSqlRawAsync(@"ALTER TABLE IF EXISTS ""Transfers"" ADD COLUMN IF NOT EXISTS ""RowVersion"" integer NOT NULL DEFAULT 1;");
        await ExecuteSqlSafeAsync(context, Migrations.AddTaxFilingConfirmations.UpSql, logger);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchConversionRulesAndNotifications.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.ScheduleFefoDiscounts.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.RemoveGoodsReceiptFreight.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchProductAllowedSupplierIds.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddProductImageUrlsJson.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchProductProcessedPrice.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.AddSupplierPoModificationRules.UpSql);
        await context.Database.ExecuteSqlRawAsync(Migrations.MakeSupplierReturnGoodsReceiptNullable.UpSql);

        await EnsureMissingModelSchemaAsync(context, logger);
        await SyncMissingColumnsAsync(context, logger);

        var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" varchar(150) NOT NULL PRIMARY KEY,
                    "ProductVersion" varchar(32) NOT NULL
                );
                """);
        }
        foreach (var migrationId in pending)
        {
            await RecordMigrationAsync(context, migrationId);
        }

        logger?.LogInformation(
            "Startup schema sync verified in {ElapsedMs} ms (recorded {PendingCount} pending migrations).",
            sw.ElapsedMilliseconds,
            pending.Count);
    }

    private static async Task EnsureSupplierDispatchSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        // 1. Tạo các bảng độc lập trước (CREATE TABLE IF NOT EXISTS)
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""SupplierDispatchPackages"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""DispatchBatchId"" uuid NOT NULL,
    ""SupplierId"" uuid NOT NULL,
    ""SupplierCodeSnapshot"" character varying(50) NOT NULL,
    ""SupplierNameSnapshot"" character varying(250) NOT NULL,
    ""EmailTo"" character varying(200) NOT NULL,
    ""EmailCcJson"" text NOT NULL DEFAULT '[]',
    ""EmailSendMode"" character varying(30) NOT NULL,
    ""ScheduledSendAtUtc"" timestamp without time zone NULL,
    ""EmailStatus"" character varying(30) NOT NULL,
    ""GenerationStatus"" character varying(30) NOT NULL,
    ""FileName"" character varying(255) NULL,
    ""FileStorageKey"" character varying(500) NULL,
    ""FileSize"" bigint NULL,
    ""FileChecksum"" character varying(128) NULL,
    ""AttemptCount"" integer NOT NULL DEFAULT 0,
    ""LastError"" character varying(2000) NULL,
    ""GeneratedAtUtc"" timestamp without time zone NULL,
    ""SentAtUtc"" timestamp without time zone NULL,
    ""Note"" character varying(500) NULL,
    ""IdempotencyKey"" character varying(100) NULL,
    ""ProcessingLeaseUntilUtc"" timestamp without time zone NULL,
    ""ProcessingLockedBy"" character varying(100) NULL,
    ""CreatedBy"" uuid NULL,
    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp without time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false
);

CREATE TABLE IF NOT EXISTS ""SupplierDispatchPackageItems"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""PackageId"" uuid NOT NULL,
    ""PurchaseOrderId"" uuid NOT NULL,
    ""CreatedBy"" uuid NULL,
    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp without time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false
);

CREATE TABLE IF NOT EXISTS ""PurchaseOrderRevisions"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""PurchaseOrderId"" uuid NOT NULL,
    ""RevisionNumber"" integer NOT NULL,
    ""PreviousDataSnapshotJson"" text NULL,
    ""NewDataSnapshotJson"" text NULL,
    ""ChangedByUserId"" character varying(50) NULL,
    ""ChangedAtUtc"" timestamp without time zone NOT NULL,
    ""ChangeReason"" character varying(500) NULL,
    ""CreatedBy"" uuid NULL,
    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp without time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false
);

CREATE TABLE IF NOT EXISTS ""OutboxMessages"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""Type"" character varying(100) NOT NULL,
    ""PayloadJson"" text NOT NULL,
    ""IdempotencyKey"" character varying(120) NOT NULL,
    ""Status"" character varying(30) NOT NULL,
    ""AttemptCount"" integer NOT NULL DEFAULT 0,
    ""NextAttemptAtUtc"" timestamp without time zone NULL,
    ""ProcessedAtUtc"" timestamp without time zone NULL,
    ""LockedUntilUtc"" timestamp without time zone NULL,
    ""LockedBy"" character varying(100) NULL,
    ""LastError"" character varying(2000) NULL,
    ""CreatedBy"" uuid NULL,
    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp without time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false
);

CREATE TABLE IF NOT EXISTS ""PlatformSettings"" (
    ""Id"" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    ""TrialDays"" integer NOT NULL DEFAULT 3,
    ""GracePeriodDays"" integer NOT NULL DEFAULT 7,
    ""BranchAddonPriceMonthly"" numeric(18,2) NOT NULL DEFAULT 80000,
    ""StorageAddonPricePerGbMonthly"" numeric(18,2) NOT NULL DEFAULT 15000,
    ""MasterBankCode"" character varying(50) NOT NULL DEFAULT 'MBBank',
    ""MasterBankName"" character varying(200) NOT NULL DEFAULT 'MB Bank (Ngân hàng Quân Đội)',
    ""MasterAccountNumber"" character varying(50) NOT NULL DEFAULT '190065228888',
    ""MasterAccountName"" character varying(200) NOT NULL DEFAULT 'CONG TY TNHH PHAN MEM MT-GRMS',
    ""SupportHotline"" character varying(50) NOT NULL DEFAULT '1900 6522',
    ""SupportEmail"" character varying(100) NOT NULL DEFAULT 'support@thviet.vn',
    ""SupportZalo"" character varying(100) NOT NULL DEFAULT '0912345678',
    ""IsMaintenanceMode"" boolean NOT NULL DEFAULT false,
    ""MaintenanceMessage"" character varying(500) NULL,
    ""MaintenanceExpectedEndTime"" timestamp with time zone NULL,
    ""UpdatedAt"" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedBy"" character varying(100) NULL
);

ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP;
ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean NOT NULL DEFAULT false;

INSERT INTO ""PlatformSettings"" (""Id"", ""TrialDays"", ""GracePeriodDays"", ""BranchAddonPriceMonthly"", ""StorageAddonPricePerGbMonthly"", ""MasterBankCode"", ""MasterBankName"", ""MasterAccountNumber"", ""MasterAccountName"", ""SupportHotline"", ""SupportEmail"", ""SupportZalo"", ""IsMaintenanceMode"", ""MaintenanceMessage"", ""UpdatedAt"", ""CreatedAt"", ""IsDeleted"")
OVERRIDING SYSTEM VALUE
VALUES (1, 3, 7, 80000, 15000, 'MBBank', 'MB Bank (Ngân hàng Quân Đội)', '190065228888', 'CONG TY TNHH PHAN MEM MT-GRMS', '1900 6522', 'support@thviet.vn', '0912345678', false, 'Hệ thống đang bảo trì nâng cấp.', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, false)
ON CONFLICT (""Id"") DO NOTHING;
");
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Lỗi khi tạo các bảng SupplierDispatch / OutboxMessages");
        }

        // 2. Bổ sung các cột mới vào các bảng đã tồn tại
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
ALTER TABLE IF EXISTS ""Packages"" ADD COLUMN IF NOT EXISTS ""Name"" character varying(200) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""DispatchPackageId"" uuid NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""SupplierCodeSnapshot"" character varying(50) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""SupplierNameSnapshot"" character varying(250) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""SupplierEmailSnapshot"" character varying(200) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""StoreCodeSnapshot"" character varying(50) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""StoreNameSnapshot"" character varying(250) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""StoreAddressSnapshot"" character varying(500) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""StorePhoneSnapshot"" character varying(50) NULL;

ALTER TABLE IF EXISTS ""PurchaseOrderDetails"" ADD COLUMN IF NOT EXISTS ""ProductCodeSnapshot"" character varying(50) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrderDetails"" ADD COLUMN IF NOT EXISTS ""ProductNameSnapshot"" character varying(250) NULL;
ALTER TABLE IF EXISTS ""PurchaseOrderDetails"" ADD COLUMN IF NOT EXISTS ""PurchaseUnitNameSnapshot"" character varying(50) NULL;

ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""RevisionNumber"" integer NOT NULL DEFAULT 1;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""LastAmendedAtUtc"" timestamp without time zone NULL;
ALTER TABLE IF EXISTS ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""LastAmendedByUserId"" character varying(50) NULL;

ALTER TABLE IF EXISTS ""SupplierDispatchPackages"" ADD COLUMN IF NOT EXISTS ""PackageRevisionNumber"" integer NOT NULL DEFAULT 1;
ALTER TABLE IF EXISTS ""SupplierDispatchPackages"" ADD COLUMN IF NOT EXISTS ""SupersededByPackageId"" uuid NULL;

ALTER TABLE IF EXISTS ""SupplierBranch"" ADD COLUMN IF NOT EXISTS ""DeliveryDaysJson"" character varying(500) NULL;
ALTER TABLE IF EXISTS ""SupplierBranch"" ADD COLUMN IF NOT EXISTS ""DeliveryWeekdaysMask"" integer NULL;

ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""CutoffDayOffset"" integer NOT NULL DEFAULT 1;
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""CutoffTime"" character varying(10) NOT NULL DEFAULT '17:00';
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""DeliveryWeekdaysMask"" integer NOT NULL DEFAULT 127;
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""DeliveryDaysJson"" text NOT NULL DEFAULT '[""Mon"",""Tue"",""Wed"",""Thu"",""Fri"",""Sat""]';
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""MinOrderQuantity"" integer NOT NULL DEFAULT 0;
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""AllowUrgent"" boolean NOT NULL DEFAULT FALSE;
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""UrgentLeadTimeHours"" integer NOT NULL DEFAULT 4;
ALTER TABLE IF EXISTS ""Suppliers"" ADD COLUMN IF NOT EXISTS ""UrgentFeePercent"" numeric(5,2) NOT NULL DEFAULT 0;

ALTER TABLE IF EXISTS ""SupplierProducts"" ADD COLUMN IF NOT EXISTS ""AllowedShortageQuantity"" integer NOT NULL DEFAULT 0;

-- RULE giá nguồn: AgreedWholesalePrice nullable (0 cũ → NULL = chưa thỏa thuận)
DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM information_schema.columns
        WHERE table_name = 'SupplierProducts' AND column_name = 'AgreedWholesalePrice'
    ) THEN
        ALTER TABLE ""SupplierProducts"" ALTER COLUMN ""AgreedWholesalePrice"" DROP NOT NULL;
        UPDATE ""SupplierProducts"" SET ""AgreedWholesalePrice"" = NULL WHERE ""AgreedWholesalePrice"" = 0;
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'SupplierDeliveryConfigs')
       AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'SupplierDeliveryConfigs' AND column_name = 'CutoffDayOffset') THEN
        UPDATE ""Suppliers"" s
        SET ""CutoffDayOffset"" = c.""CutoffDayOffset"",
            ""CutoffTime"" = COALESCE(c.""CutoffTime"", '17:00'),
            ""DeliveryWeekdaysMask"" = c.""DeliveryWeekdaysMask"",
            ""DeliveryDaysJson"" = COALESCE(c.""DeliveryDaysJson"", '[""Mon"",""Tue"",""Wed"",""Thu"",""Fri"",""Sat""]'),
            ""MinOrderQuantity"" = c.""MinOrderQuantity"",
            ""AllowUrgent"" = c.""AllowUrgent"",
            ""UrgentLeadTimeHours"" = c.""UrgentLeadTimeHours"",
            ""UrgentFeePercent"" = c.""UrgentFeePercent""
        FROM ""SupplierDeliveryConfigs"" c
        WHERE s.""Id"" = c.""SupplierId"";

        IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'SupplierBlackoutDates' AND column_name = 'SupplierDeliveryConfigId') THEN
            UPDATE ""SupplierBlackoutDates"" b
            SET ""SupplierId"" = c.""SupplierId""
            FROM ""SupplierDeliveryConfigs"" c
            WHERE b.""SupplierDeliveryConfigId"" = c.""Id"" AND (b.""SupplierId"" IS NULL OR b.""SupplierId"" = '00000000-0000-0000-0000-000000000000');
        END IF;

        DROP TABLE IF EXISTS ""SupplierDeliveryConfigs"" CASCADE;
    END IF;

    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'SupplierBlackoutDates' AND column_name = 'SupplierDeliveryConfigId') THEN
        ALTER TABLE ""SupplierBlackoutDates"" DROP COLUMN IF EXISTS ""SupplierDeliveryConfigId"";
    END IF;
END $$;
");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi bổ sung cột bảng PurchaseOrders/SupplierDispatchPackages/Suppliers");
        }

        // 3. Tạo các chỉ mục Index
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PurchaseOrderRevisions_Tenant_Po_Rev""
    ON ""PurchaseOrderRevisions"" (""TenantId"", ""PurchaseOrderId"", ""RevisionNumber"");

DROP INDEX IF EXISTS ""IX_SupplierDispatchPackageItems_PurchaseOrderId"";
CREATE UNIQUE INDEX IF NOT EXISTS ""IX_SupplierDispatchPackageItems_PurchaseOrderId_Active""
    ON ""SupplierDispatchPackageItems"" (""PurchaseOrderId"") WHERE ""IsDeleted"" = false;

CREATE UNIQUE INDEX IF NOT EXISTS ""IX_OutboxMessages_TenantId_IdempotencyKey""
    ON ""OutboxMessages"" (""TenantId"", ""IdempotencyKey"");
");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi tạo index OutboxMessages / PurchaseOrderRevisions");
        }
    }

    private static async Task ExecuteSqlSafeAsync(AppDbContext context, string sql, ILogger? logger = null)
    {
        if (!context.Database.IsRelational())
        {
            return;
        }
        try
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "ExecuteSqlSafe warning: {Sql}", sql);
        }
    }

    /// <summary>
    /// Đồng bộ cột còn thiếu: với mỗi bảng đã tồn tại trong DB nhưng thiếu cột so với EF model
    /// (do DB cũ chưa theo kịp code sau khi merge), tự động ADD COLUMN IF NOT EXISTS.
    /// Cột NOT NULL được gán DEFAULT an toàn theo kiểu dữ liệu để không lỗi với dữ liệu hiện có.
    /// </summary>
    private static async Task SyncMissingColumnsAsync(AppDbContext context, ILogger? logger = null)
    {
        if (!context.Database.IsRelational())
        {
            return;
        }

        HashSet<string>? existingTables = null;
        HashSet<string>? existingColumns = null;
        if (context.Database.IsNpgsql())
        {
            try
            {
                var tables = await context.Database
                    .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
                    .ToListAsync();
                existingTables = new HashSet<string>(tables, StringComparer.Ordinal);

                var cols = await context.Database
                    .SqlQueryRaw<string>("SELECT table_name || '.' || column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'public'")
                    .ToListAsync();
                existingColumns = new HashSet<string>(cols, StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                logger?.LogDebug(ex, "Không đọc được information_schema, dùng fallback tuần tự.");
            }
        }

        foreach (var entityType in context.Model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (string.IsNullOrEmpty(table)) continue;
            if (existingTables != null && !existingTables.Contains(table)) continue;
            var store = StoreObjectIdentifier.Table(table, entityType.GetSchema());

            foreach (var prop in entityType.GetProperties())
            {
                var column = prop.GetColumnName(store);
                var type = prop.GetColumnType(store);
                if (string.IsNullOrEmpty(column) || string.IsNullOrEmpty(type) || column == "xmin") continue;
                if (existingColumns != null && existingColumns.Contains($"{table}.{column}")) continue;

                var t = type.ToLowerInvariant();
                string? defaultExpr = prop.GetDefaultValueSql(store);
                if (defaultExpr == null)
                {
                    defaultExpr = t.StartsWith("uuid") ? "'00000000-0000-0000-0000-000000000000'"
                        : t.StartsWith("bool") ? "false"
                        : t.StartsWith("interval") ? "INTERVAL '0 seconds'"
                        : (t.StartsWith("int") || t.StartsWith("bigint") || t.StartsWith("smallint")
                            || t.StartsWith("numeric") || t.StartsWith("decimal") || t.StartsWith("double") || t.StartsWith("real")) ? "0"
                        : t.StartsWith("timestamp") ? "CURRENT_TIMESTAMP"
                        : (t.StartsWith("text") || t.StartsWith("character")) ? "''"
                        : null;
                }

                var nullable = prop.IsColumnNullable(store);
                var ddl = nullable || defaultExpr == null
                    ? $"ALTER TABLE IF EXISTS \"{table}\" ADD COLUMN IF NOT EXISTS \"{column}\" {type} NULL;"
                    : $"ALTER TABLE IF EXISTS \"{table}\" ADD COLUMN IF NOT EXISTS \"{column}\" {type} NOT NULL DEFAULT {defaultExpr};";

                try
                {
                    // Bảng chưa tồn tại sẽ báo 42P01 → bỏ qua; chỉ bổ sung cột cho bảng đã có
                    await context.Database.ExecuteSqlRawAsync(ddl.Replace("{", "{{").Replace("}", "}}"));
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "SyncMissingColumns bỏ qua: {Ddl}", ddl);
                }
            }
        }
    }

    private static async Task EnsureBranchColumnsAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                ALTER TABLE ""Branches"" ADD COLUMN IF NOT EXISTS ""Email"" character varying(150) NULL;
                ALTER TABLE ""Branches"" ADD COLUMN IF NOT EXISTS ""ManagerName"" character varying(150) NULL;
                ALTER TABLE ""Branches"" ADD COLUMN IF NOT EXISTS ""IsHeadquarter"" boolean NOT NULL DEFAULT false;
            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ các cột Email, ManagerName, IsHeadquarter cho bảng Branches.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ cột cho bảng Branches");
        }
    }

    private static async Task EnsureBranchProductsSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS ""BranchProducts"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""BranchId"" uuid NOT NULL,
                    ""ProductId"" uuid NOT NULL,
                    ""SellingPriceOverride"" numeric(18,2) NULL,
                    ""Status"" character varying(20) NOT NULL DEFAULT 'Active',
                    ""ShelfLocation"" character varying(50) NULL,
                    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
                    ""UpdatedAt"" timestamp with time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE,
                    ""CreatedBy"" uuid NULL
                );
                CREATE INDEX IF NOT EXISTS ""IX_BranchProducts_BranchId"" ON ""BranchProducts"" (""BranchId"");
                CREATE INDEX IF NOT EXISTS ""IX_BranchProducts_ProductId"" ON ""BranchProducts"" (""ProductId"");

                WITH ranked_bp AS (
                    SELECT ""Id"",
                           ROW_NUMBER() OVER (PARTITION BY ""TenantId"", ""BranchId"", ""ProductId"" ORDER BY ""CreatedAt"" ASC) AS rn
                    FROM ""BranchProducts""
                    WHERE ""IsDeleted"" = false
                )
                DELETE FROM ""BranchProducts""
                WHERE ""Id"" IN (SELECT ""Id"" FROM ranked_bp WHERE rn > 1);

                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BranchProducts_TenantId_BranchId_ProductId""
                    ON ""BranchProducts"" (""TenantId"", ""BranchId"", ""ProductId"")
                    WHERE ""IsDeleted"" = false;

                CREATE TABLE IF NOT EXISTS ""BranchProductUnitPrices"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""BranchProductId"" uuid NOT NULL,
                    ""ProductUnitId"" uuid NOT NULL,
                    ""SellingPriceOverride"" numeric(18,2) NOT NULL,
                    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
                    ""UpdatedAt"" timestamp with time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE,
                    ""CreatedBy"" uuid NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BranchProductUnitPrices_BranchProductId_ProductUnitId""
                    ON ""BranchProductUnitPrices"" (""BranchProductId"", ""ProductUnitId"")
                    WHERE ""IsDeleted"" = false;

                ALTER TABLE ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""RetailPrice"" numeric(18,2) NULL;
                ALTER TABLE ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""ShelfLocation"" character varying(100) NULL;

                INSERT INTO ""BranchProducts"" (""Id"", ""TenantId"", ""BranchId"", ""ProductId"", ""SellingPriceOverride"", ""Status"", ""ShelfLocation"", ""CreatedAt"", ""IsDeleted"")
                SELECT
                    md5(bs.""TenantId"" || ':' || bs.""BranchId""::text || ':' || bs.""ProductId""::text)::uuid,
                    bs.""TenantId"",
                    bs.""BranchId"",
                    bs.""ProductId"",
                    MAX(bs.""RetailPrice""),
                    'Active',
                    MAX(bs.""ShelfLocation""),
                    NOW() AT TIME ZONE 'UTC',
                    false
                FROM ""BranchStocks"" bs
                INNER JOIN ""Branches"" b ON b.""BranchID"" = bs.""BranchId"" AND b.""TenantID"" = bs.""TenantId"" AND b.""IsDeleted"" = false
                INNER JOIN ""Products"" p ON p.""ProductID"" = bs.""ProductId"" AND p.""TenantID"" = bs.""TenantId"" AND p.""IsDeleted"" = false
                WHERE bs.""IsDeleted"" = false
                  AND NOT EXISTS (
                      SELECT 1 FROM ""BranchProducts"" bp
                      WHERE bp.""TenantId"" = bs.""TenantId""
                        AND bp.""BranchId"" = bs.""BranchId""
                        AND bp.""ProductId"" = bs.""ProductId""
                  )
                GROUP BY bs.""TenantId"", bs.""BranchId"", bs.""ProductId"";
            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ bảng BranchProducts, BranchProductUnitPrices và backfill theo chi nhánh.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ bảng BranchProducts");
        }
    }

    private static async Task EnsureWeightRepackSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""AllowRepack"" boolean NOT NULL DEFAULT FALSE;
                ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""SellRawByWeight"" boolean NOT NULL DEFAULT TRUE;
                ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""ProcessedSellingPricePerKg"" numeric(18,2) NULL;
                ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""NearExpiryThresholdDays"" integer NULL;

                CREATE TABLE IF NOT EXISTS ""RepackOrders"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""Code"" character varying(40) NOT NULL,
                    ""BranchId"" uuid NOT NULL,
                    ""ProductId"" uuid NOT NULL,
                    ""BranchStockId"" uuid NOT NULL,
                    ""RepackType"" character varying(20) NOT NULL DEFAULT 'PORTIONING',
                    ""InputWeight"" numeric(18,3) NOT NULL DEFAULT 0,
                    ""WasteWeight"" numeric(18,3) NOT NULL DEFAULT 0,
                    ""WasteReason"" character varying(40) NULL,
                    ""WasteNote"" character varying(500) NULL,
                    ""UnitCostSnapshot"" numeric(18,2) NOT NULL DEFAULT 0,
                    ""WasteCostAmount"" numeric(18,2) NOT NULL DEFAULT 0,
                    ""DefaultUnitPricePerKg"" numeric(18,2) NOT NULL DEFAULT 0,
                    ""Status"" character varying(20) NOT NULL DEFAULT 'COMPLETED',
                    ""CompletedAt"" timestamp without time zone NULL,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE
                );

                CREATE UNIQUE INDEX IF NOT EXISTS ""UX_RepackOrders_Tenant_Code""
                    ON ""RepackOrders"" (""TenantId"", ""Code"");
                CREATE INDEX IF NOT EXISTS ""IX_RepackOrders_Tenant_BranchStock""
                    ON ""RepackOrders"" (""TenantId"", ""BranchStockId"");

                CREATE TABLE IF NOT EXISTS ""Packages"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""BranchId"" uuid NOT NULL,
                    ""ProductId"" uuid NOT NULL,
                    ""BranchStockId"" uuid NOT NULL,
                    ""InternalCode"" character varying(40) NOT NULL,
                    ""Barcode"" character varying(50) NULL,
                    ""NetWeight"" numeric(18,3) NOT NULL DEFAULT 0,
                    ""SellingPrice"" numeric(18,2) NOT NULL DEFAULT 0,
                    ""ExpiryDate"" timestamp without time zone NULL,
                    ""RepackType"" character varying(20) NOT NULL DEFAULT 'PORTIONING',
                    ""RepackOrderId"" uuid NULL,
                    ""GoodsReceiptLineId"" uuid NULL,
                    ""Status"" character varying(20) NOT NULL DEFAULT 'AVAILABLE',
                    ""VoidMode"" character varying(30) NULL,
                    ""VoidReason"" character varying(500) NULL,
                    ""SoldOrderId"" uuid NULL,
                    ""SoldOrderDetailId"" uuid NULL,
                    ""SoldAt"" timestamp without time zone NULL,
                    ""PriceHistoryJson"" text NULL,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE
                );

                CREATE UNIQUE INDEX IF NOT EXISTS ""UX_Packages_Tenant_InternalCode""
                    ON ""Packages"" (""TenantId"", ""InternalCode"");
                CREATE UNIQUE INDEX IF NOT EXISTS ""UX_Packages_Tenant_Barcode""
                    ON ""Packages"" (""TenantId"", ""Barcode"") WHERE ""Barcode"" IS NOT NULL;
                CREATE INDEX IF NOT EXISTS ""IX_Packages_BranchStock_Status""
                    ON ""Packages"" (""BranchStockId"", ""Status"");

                ALTER TABLE IF EXISTS ""Packages"" ADD COLUMN IF NOT EXISTS ""ManufactureDate"" timestamp without time zone NULL;

                ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""PackageId"" uuid NULL;
            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ schema Weight / Repack / Package.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ schema Weight Repack");
        }
    }

    private static async Task EnsureSupplierExchangeSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS ""SupplierReturnPolicies"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""SupplierId"" uuid NOT NULL,
                    ""AllowReturn"" boolean NOT NULL DEFAULT TRUE,
                    ""AllowedReturnTypesJson"" character varying(1000) NOT NULL DEFAULT '[""QUALITY_DEFECT"",""NEAR_EXPIRY"",""WRONG_ITEM""]',
                    ""AllowedResolutionTypesJson"" character varying(1000) NOT NULL DEFAULT '[""REDUCE_PAYABLE"",""EXCHANGE"",""REFUND""]',
                    ""DefaultResolutionType"" character varying(50) NOT NULL DEFAULT 'REDUCE_PAYABLE',
                    ""NearExpiryMinDaysLeft"" integer NULL,
                    ""RequireEvidenceImage"" boolean NOT NULL DEFAULT TRUE,
                    ""MaxReturnDaysAfterReceipt"" integer NULL,
                    ""CostShareEnabled"" boolean NOT NULL DEFAULT FALSE,
                    ""StoreCostSharePercent"" numeric(5,2) NULL,
                    ""SupplierCostSharePercent"" numeric(5,2) NULL,
                    ""CostShareBase"" character varying(32) NOT NULL DEFAULT 'REPLACEMENT_VALUE',
                    ""RequireStorePaymentBeforeReplacement"" boolean NOT NULL DEFAULT TRUE,
                    ""Notes"" character varying(2000) NULL,
                    ""IsActive"" boolean NOT NULL DEFAULT TRUE,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE
                );

                CREATE INDEX IF NOT EXISTS ""IX_SupplierReturnPolicies_Tenant_Supplier_Active""
                    ON ""SupplierReturnPolicies"" (""TenantId"", ""SupplierId"", ""IsActive"");

                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""ReplacementStatus"" character varying(50) NULL DEFAULT 'NOT_REQUIRED';
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""PolicyId"" uuid NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""PolicySnapshotJson"" text NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""StoreCostSharePercentSnapshot"" numeric(5,2) NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""SupplierCostSharePercentSnapshot"" numeric(5,2) NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""ReplacementValue"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""StorePayableAmount"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""StorePaidAmount"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""SupplierBearAmount"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""SupplierConfirmedBy"" character varying(100) NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""HandoverNote"" character varying(1000) NULL;

                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""ExchangePoOrderedQty"" numeric(18,3) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""ReplacementUnitPrice"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""CategoryId"" uuid NULL;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""CategoryName"" character varying(200) NULL;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""StoreCostSharePercentSnapshot"" numeric(5,2) NULL;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""SupplierCostSharePercentSnapshot"" numeric(5,2) NULL;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""LineReplacementValue"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""StorePayableAmount"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""SupplierBearAmount"" numeric(18,2) NOT NULL DEFAULT 0;

                ALTER TABLE ""SupplierReturnPolicies"" ADD COLUMN IF NOT EXISTS ""CostShareByCategoryEnabled"" boolean NOT NULL DEFAULT FALSE;

                CREATE TABLE IF NOT EXISTS ""SupplierReturnPolicyCategoryCostShares"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""PolicyId"" uuid NOT NULL,
                    ""CategoryId"" uuid NOT NULL,
                    ""StoreCostSharePercent"" numeric(5,2) NOT NULL DEFAULT 0,
                    ""SupplierCostSharePercent"" numeric(5,2) NOT NULL DEFAULT 0,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT FALSE
                );

                DROP INDEX IF EXISTS ""IX_SupplierReturnPolicyCategoryCostShares_Tenant_Policy_Category"";
                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_SupplierReturnPolicyCategoryCostShares_Tenant_Policy_Category""
                    ON ""SupplierReturnPolicyCategoryCostShares"" (""TenantId"", ""PolicyId"", ""CategoryId"")
                    WHERE (""IsDeleted"" = FALSE);

                ALTER TABLE ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""SourceType"" character varying(50) NULL;
                ALTER TABLE ""PurchaseOrders"" ADD COLUMN IF NOT EXISTS ""SourceSupplierReturnId"" uuid NULL;
                ALTER TABLE ""PurchaseOrderDetails"" ADD COLUMN IF NOT EXISTS ""SourceSupplierReturnLineId"" uuid NULL;
            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ schema Supplier Exchange / Return Policy.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ schema Supplier Exchange");
        }
    }

    private static async Task EnsureStocktakesSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                ALTER TABLE ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""QuantityQuarantined"" numeric(18,3) NOT NULL DEFAULT 0.000;

                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""StocktakeId"" uuid NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""StocktakeCode"" character varying(50) NULL;
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""ResolutionType"" character varying(50) NULL DEFAULT 'REDUCE_PAYABLE';
                ALTER TABLE ""SupplierReturns"" ADD COLUMN IF NOT EXISTS ""SettlementStatus"" character varying(50) NULL DEFAULT 'UNSETTLED';

                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""StocktakeLineId"" uuid NULL;
                ALTER TABLE ""SupplierReturnLines"" ADD COLUMN IF NOT EXISTS ""SupplierAcceptedQty"" numeric(18,3) NOT NULL DEFAULT 0.000;
                UPDATE ""SupplierReturnLines"" SET ""SupplierAcceptedQty"" = 0 WHERE ""SupplierAcceptedQty"" IS NULL;
                ALTER TABLE ""SupplierReturnLines"" ALTER COLUMN ""SupplierAcceptedQty"" SET DEFAULT 0.000;
                ALTER TABLE ""SupplierReturnLines"" ALTER COLUMN ""SupplierAcceptedQty"" SET NOT NULL;

                -- Schema cũ từng lưu TotalAmount trực tiếp và đặt NOT NULL. Model hiện tại tính
                -- LineTotal từ RequestedQty * UnitCost nên EF không còn gửi cột legacy này.
                -- Giữ cột để tương thích dữ liệu cũ nhưng cấp default để INSERT mới không thất bại.
                DO $legacy$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public'
                          AND table_name = 'SupplierReturnLines'
                          AND column_name = 'TotalAmount'
                    ) THEN
                        ALTER TABLE ""SupplierReturnLines"" ALTER COLUMN ""TotalAmount"" SET DEFAULT 0;
                        UPDATE ""SupplierReturnLines"" SET ""TotalAmount"" = 0 WHERE ""TotalAmount"" IS NULL;
                    END IF;
                END $legacy$;

                CREATE TABLE IF NOT EXISTS ""Stocktakes"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""Code"" character varying(50) NOT NULL,
                    ""BranchId"" uuid NOT NULL,
                    ""Scope"" character varying(50) NOT NULL DEFAULT 'LOT',
                    ""ReasonType"" character varying(50) NOT NULL DEFAULT 'PERIODIC',
                    ""Status"" character varying(50) NOT NULL DEFAULT 'DRAFT',
                    ""CreatedByName"" character varying(150) NULL,
                    ""StartedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""SubmittedAt"" timestamp without time zone NULL,
                    ""ReviewedByUserId"" uuid NULL,
                    ""ReviewedByName"" character varying(150) NULL,
                    ""ReviewedAt"" timestamp without time zone NULL,
                    ""ReviewNote"" character varying(1000) NULL,
                    ""Note"" character varying(1000) NULL,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT false
                );

                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Stocktakes_TenantId_Code"" ON ""Stocktakes"" (""TenantId"", ""Code"");
                CREATE INDEX IF NOT EXISTS ""IX_Stocktakes_TenantId_BranchId_Status"" ON ""Stocktakes"" (""TenantId"", ""BranchId"", ""Status"");

                CREATE TABLE IF NOT EXISTS ""StocktakeLines"" (
                    ""Id"" uuid NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""StocktakeId"" uuid NOT NULL REFERENCES ""Stocktakes""(""Id"") ON DELETE CASCADE,
                    ""ProductId"" uuid NOT NULL,
                    ""BranchStockId"" uuid NULL,
                    ""BatchCode"" character varying(100) NULL,
                    ""ManufactureDate"" timestamp without time zone NULL,
                    ""ExpiryDate"" timestamp without time zone NULL,
                    ""UnitCost"" numeric(18,2) NOT NULL DEFAULT 0.00,
                    ""SystemQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""GoodQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""DefectiveQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""DamagedQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""NearExpiryQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""ExpiredQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""ActualQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""VarianceQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""DefectiveReasonCode"" character varying(50) NULL,
                    ""NearExpiryAction"" character varying(50) NULL,
                    ""ReturnedQty"" numeric(18,3) NOT NULL DEFAULT 0.000,
                    ""OriginalGrnId"" uuid NULL,
                    ""OriginalGrnLineId"" uuid NULL,
                    ""OriginalGrnCode"" character varying(50) NULL,
                    ""SupplierId"" uuid NULL,
                    ""EvidenceUrl"" character varying(1000) NULL,
                    ""Note"" character varying(1000) NULL,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    ""UpdatedAt"" timestamp without time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT false
                );

                CREATE INDEX IF NOT EXISTS ""IX_StocktakeLines_StocktakeId"" ON ""StocktakeLines"" (""StocktakeId"");
                CREATE INDEX IF NOT EXISTS ""IX_StocktakeLines_BranchStockId"" ON ""StocktakeLines"" (""BranchStockId"");
                CREATE INDEX IF NOT EXISTS ""IX_StocktakeLines_ProductId"" ON ""StocktakeLines"" (""ProductId"");
            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ bảng Stocktakes, StocktakeLines và các cột mở rộng BranchStocks/SupplierReturns.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ bảng Stocktakes");
        }
    }

    private static async Task EnsureTenantSubscriptionColumnsAsync(AppDbContext context, ILogger? logger = null)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""ExtraBranches"" integer NOT NULL DEFAULT 0;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""ExtraStorageGb"" integer NOT NULL DEFAULT 0;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""StorageAddonExpiresAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""StorageUsedBytes"" bigint NOT NULL DEFAULT 0;
                CREATE TABLE IF NOT EXISTS ""TenantMedia"" (
                    ""Id"" text NOT NULL PRIMARY KEY,
                    ""TenantId"" text NOT NULL,
                    ""PublicId"" text NOT NULL,
                    ""Url"" text NOT NULL,
                    ""Bytes"" bigint NOT NULL,
                    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT now(),
                    ""UpdatedAt"" timestamp with time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT false
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_TenantMedia_PublicId"" ON ""TenantMedia"" (""PublicId"");
                CREATE INDEX IF NOT EXISTS ""IX_TenantMedia_TenantId"" ON ""TenantMedia"" (""TenantId"");
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""HasStaffManagementAddon"" boolean NOT NULL DEFAULT false;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""SubscriptionStatus"" character varying(30) NOT NULL DEFAULT 'NO_PLAN';
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""WalletBalance"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""SubscriptionExpiresAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""TrialStartedAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""TrialExpiresAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""FirstPaidAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""GracePeriodExpiresAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""LockType"" character varying(50) NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""LockReason"" character varying(500) NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""LockedAt"" timestamp with time zone NULL;
                ALTER TABLE ""Tenants"" ADD COLUMN IF NOT EXISTS ""LockedBy"" character varying(100) NULL;

                ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""NormalizedEmail"" character varying(100) NOT NULL DEFAULT '';
                ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""NormalizedPhone"" character varying(20) NULL;
                ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""TrialConsumedAt"" timestamp with time zone NULL;

                UPDATE ""Users""
                SET ""NormalizedEmail"" = LOWER(TRIM(""Email""))
                WHERE ""NormalizedEmail"" = '' AND ""Email"" IS NOT NULL AND TRIM(""Email"") <> '';

                DROP TABLE IF EXISTS ""RegistrationOtpChallenges"";

                CREATE TABLE IF NOT EXISTS ""WalletTransactions"" (
                    ""Id"" character varying(50) NOT NULL PRIMARY KEY,
                    ""TenantId"" character varying(50) NOT NULL,
                    ""TransactionCode"" character varying(50) NOT NULL,
                    ""Type"" character varying(40) NOT NULL,
                    ""Amount"" numeric(18,2) NOT NULL,
                    ""BalanceBefore"" numeric(18,2) NOT NULL,
                    ""BalanceAfter"" numeric(18,2) NOT NULL,
                    ""Description"" character varying(255) NOT NULL,
                    ""PaymentMethod"" character varying(50) NOT NULL,
                    ""Status"" character varying(30) NOT NULL DEFAULT 'SUCCESS',
                    ""ReferenceCode"" character varying(100) NULL,
                    ""Metadata"" character varying(1000) NULL,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
                    ""UpdatedAt"" timestamp with time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT false
                );
                CREATE INDEX IF NOT EXISTS ""IX_WalletTransactions_TenantId"" ON ""WalletTransactions"" (""TenantId"");
                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_WalletTransactions_TransactionCode"" ON ""WalletTransactions"" (""TransactionCode"");
                CREATE INDEX IF NOT EXISTS ""IX_WalletTransactions_ReferenceCode"" ON ""WalletTransactions"" (""ReferenceCode"");


                CREATE TABLE IF NOT EXISTS ""LoyaltySettings"" (
                    ""LoyaltySettingID"" uuid NOT NULL PRIMARY KEY,
                    ""TenantID"" character varying(50) NOT NULL,
                    ""IsEnabled"" boolean NOT NULL DEFAULT true,
                    ""EarningRateAmount"" numeric(18,2) NOT NULL DEFAULT 10000.00,
                    ""EarningPoints"" integer NOT NULL DEFAULT 1,
                    ""RedemptionRatePoints"" integer NOT NULL DEFAULT 1,
                    ""RedemptionRateAmount"" numeric(18,2) NOT NULL DEFAULT 1000.00,
                    ""MinRedemptionPoints"" integer NOT NULL DEFAULT 20,
                    ""PointsExpiryMonths"" integer NOT NULL DEFAULT 12,
                    ""MaxRedemptionPercent"" integer NOT NULL DEFAULT 50,
                    ""AllowPointsWithPromotions"" boolean NOT NULL DEFAULT true,
                    ""CreatedBy"" uuid NULL,
                    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
                    ""UpdatedAt"" timestamp with time zone NULL,
                    ""IsDeleted"" boolean NOT NULL DEFAULT false
                );
                ALTER TABLE IF EXISTS ""LoyaltySettings"" ADD COLUMN IF NOT EXISTS ""PointsExpiryMonths"" integer NOT NULL DEFAULT 12;
                ALTER TABLE IF EXISTS ""LoyaltySettings"" ADD COLUMN IF NOT EXISTS ""MaxRedemptionPercent"" integer NOT NULL DEFAULT 50;
                CREATE UNIQUE INDEX IF NOT EXISTS ""IX_LoyaltySettings_TenantID"" ON ""LoyaltySettings"" (""TenantID"");
                ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""ExpectedPickupDate"" timestamp with time zone NULL;


            ");
            logger?.LogInformation("[MT-GRMS] Đã đồng bộ cột Wallet/Subscription và LoyaltySettings.");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Cảnh báo khi đồng bộ cột subscription cho bảng Tenants");
        }
    }

    private static async Task EnsureMissingModelSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        if (!context.Database.IsRelational()) return;

        try
        {
            var conn = context.Database.GetDbConnection();
            var shouldClose = conn.State != System.Data.ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();

            try
            {
                var existingTables = new HashSet<string>(StringComparer.Ordinal);
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public';";
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        existingTables.Add(reader.GetString(0));
                    }
                }

                var modelTableNames = context.Model.GetEntityTypes()
                    .Where(et => et.GetViewName() == null && !string.IsNullOrEmpty(et.GetTableName()))
                    .Select(et => et.GetTableName()!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (modelTableNames.Any(t => !existingTables.Contains(t)) &&
                    context.Database.GetService<IDatabaseCreator>() is IRelationalDatabaseCreator creator)
                {
                    var createScript = creator.GenerateCreateScript();
                    var createBlocks = Regex.Matches(createScript, @"CREATE TABLE ""?(?<table>[^""\s\(]+)""?\s*\([\s\S]*?\);", RegexOptions.Multiline);
                    for (var pass = 0; pass < 2; pass++)
                    {
                        foreach (Match m in createBlocks)
                        {
                            var tbl = m.Groups["table"].Value;
                            if (existingTables.Contains(tbl)) continue;
                            var safeSql = Regex.Replace(m.Value, @"^CREATE TABLE ", "CREATE TABLE IF NOT EXISTS ");
                            try
                            {
                                await context.Database.ExecuteSqlRawAsync(safeSql);
                                existingTables.Add(tbl);
                            }
                            catch { }
                        }
                    }
                }

                var existingColumns = new HashSet<(string Table, string Column)>();
                await using (var colCmd = conn.CreateCommand())
                {
                    colCmd.CommandText = "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'public';";
                    await using var colReader = await colCmd.ExecuteReaderAsync();
                    while (await colReader.ReadAsync())
                    {
                        existingColumns.Add((colReader.GetString(0), colReader.GetString(1)));
                    }
                }

                var addedCols = 0;
                foreach (var entityType in context.Model.GetEntityTypes())
                {
                    if (entityType.GetViewName() != null) continue;
                    var tableName = entityType.GetTableName();
                    if (string.IsNullOrEmpty(tableName) || !existingTables.Contains(tableName)) continue;

                    var storeObject = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
                    foreach (var prop in entityType.GetProperties())
                    {
                        if (prop.IsPrimaryKey()) continue;
                        var colName = prop.GetColumnName(storeObject);
                        if (string.IsNullOrEmpty(colName) || existingColumns.Contains((tableName, colName))) continue;

                        var colType = prop.GetColumnType(storeObject);
                        if (string.IsNullOrEmpty(colType) || colType.Contains("serial", StringComparison.OrdinalIgnoreCase)) continue;

                        var lowerType = colType.ToLowerInvariant();
                        string constraintClause;
                        if (prop.IsNullable)
                        {
                            constraintClause = "NULL";
                        }
                        else if (lowerType.EndsWith("[]"))
                        {
                            constraintClause = "NOT NULL DEFAULT '{}'";
                        }
                        else if (lowerType.Contains("bool"))
                        {
                            constraintClause = "NOT NULL DEFAULT false";
                        }
                        else if (lowerType.StartsWith("interval"))
                        {
                            constraintClause = "NOT NULL DEFAULT INTERVAL '0 seconds'";
                        }
                        else if (lowerType.Contains("int") || lowerType.Contains("numeric") || lowerType.Contains("decimal") || lowerType.Contains("double") || lowerType.Contains("real"))
                        {
                            constraintClause = "NOT NULL DEFAULT 0";
                        }
                        else if (lowerType == "uuid")
                        {
                            constraintClause = "NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'";
                        }
                        else if (lowerType.StartsWith("timestamp"))
                        {
                            constraintClause = "NOT NULL DEFAULT CURRENT_TIMESTAMP";
                        }
                        else if (lowerType.StartsWith("time"))
                        {
                            constraintClause = "NOT NULL DEFAULT '00:00:00'";
                        }
                        else if (lowerType == "date")
                        {
                            constraintClause = "NOT NULL DEFAULT CURRENT_DATE";
                        }
                        else if (lowerType.Contains("json"))
                        {
                            constraintClause = "NOT NULL DEFAULT '{}'";
                        }
                        else
                        {
                            constraintClause = "NOT NULL DEFAULT ''";
                        }

                        var alterSql = $"ALTER TABLE \"{tableName}\" ADD COLUMN IF NOT EXISTS \"{colName}\" {colType} {constraintClause};";
                        try
                        {
                            await context.Database.ExecuteSqlRawAsync(alterSql);
                            existingColumns.Add((tableName, colName));
                            addedCols++;
                        }
                        catch (Exception colEx)
                        {
                            logger?.LogWarning(colEx, "[MT-GRMS] Không thể tự động thêm cột {Table}.{Column}", tableName, colName);
                        }
                    }
                }

                if (addedCols > 0)
                {
                    logger?.LogInformation("[MT-GRMS] Đã tự động đồng bộ {Count} cột còn thiếu từ AppDbContext Model sang PostgreSQL.", addedCols);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[MT-GRMS] Cảnh báo khi quét tự động schema thiếu từ AppDbContext Model.");
        }
    }

    private static async Task EnsureHouseholdTaxSnapshotSchemaAsync(AppDbContext context, ILogger? logger = null)
    {
        if (!context.Database.IsRelational()) return;

        try
        {
            // Bắt buộc: ADD IF NOT EXISTS không sửa cột nullable đã tồn tại trên DB cũ.
            // Không dùng ExecuteSqlSafeAsync ở đây: lỗi chuẩn hóa phải dừng khởi động.
            if (context.Database.IsNpgsql())
                await context.Database.ExecuteSqlRawAsync(Migrations.NormalizeTaxPolicyJson.UpSql.Replace("{", "{{").Replace("}", "}}"));

            // 1. Bổ sung các cột Status, RevisionNumber, SupersededSnapshotId, RectificationReason nếu chưa có
            await ExecuteSqlSafeAsync(context, @"
                ALTER TABLE IF EXISTS ""HouseholdTaxSnapshots"" ADD COLUMN IF NOT EXISTS ""Status"" integer NOT NULL DEFAULT 1;
                ALTER TABLE IF EXISTS ""HouseholdTaxSnapshots"" ADD COLUMN IF NOT EXISTS ""RevisionNumber"" integer NOT NULL DEFAULT 0;
                ALTER TABLE IF EXISTS ""HouseholdTaxSnapshots"" ADD COLUMN IF NOT EXISTS ""SupersededSnapshotId"" uuid NULL;
                ALTER TABLE IF EXISTS ""HouseholdTaxSnapshots"" ADD COLUMN IF NOT EXISTS ""RectificationReason"" character varying(1000) NULL;
            ", logger);

            // 2. Cập nhật Status = 1 (Finalized) và RevisionNumber = 0 cho các bản ghi cũ
            await ExecuteSqlSafeAsync(context, @"
                UPDATE ""HouseholdTaxSnapshots"" SET ""Status"" = 1 WHERE ""Status"" = 0 OR ""Status"" IS NULL;
                UPDATE ""HouseholdTaxSnapshots"" SET ""RevisionNumber"" = 0 WHERE ""RevisionNumber"" IS NULL;
            ", logger);

            // 3. Xóa các Unique Index cũ không lọc theo Status = 1 khiến thao tác Supersede bị vi phạm ràng buộc trùng lặp
            await ExecuteSqlSafeAsync(context, @"
DO $$
DECLARE r RECORD;
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'HouseholdTaxSnapshots') THEN
        FOR r IN (
            SELECT indexname
            FROM pg_indexes
            WHERE tablename = 'HouseholdTaxSnapshots'
              AND (
                  indexname LIKE 'IX_HouseholdTaxSnapshots_TenantId_BranchId_PeriodType_Year%'
                  OR indexname = 'UX_HouseholdTaxSnapshots_Tenant_Period_NullSafe'
                  OR indexname = 'IX_HouseholdTaxSnapshots_Tenant_Period_Revision'
              )
        ) LOOP
            EXECUTE 'DROP INDEX IF EXISTS ' || quote_ident(r.indexname);
        END LOOP;
    END IF;
END $$;
            ", logger);

            // 4. Tạo Unique Index cho active snapshot duy nhất (Status = 1) và cho Revision
            await ExecuteSqlSafeAsync(context, @"
CREATE UNIQUE INDEX IF NOT EXISTS ""UX_HouseholdTaxSnapshots_ActiveFinalized_NullSafe""
ON ""HouseholdTaxSnapshots"" (
    ""TenantId"",
    COALESCE(""BranchId"", '00000000-0000-0000-0000-000000000000'::uuid),
    ""PeriodType"",
    ""Year"",
    ""PeriodNumber"")
WHERE ""Status"" = 1;

CREATE UNIQUE INDEX IF NOT EXISTS ""UX_HouseholdTaxSnapshots_Revision_NullSafe""
ON ""HouseholdTaxSnapshots"" (
    ""TenantId"",
    COALESCE(""BranchId"", '00000000-0000-0000-0000-000000000000'::uuid),
    ""PeriodType"",
    ""Year"",
    ""PeriodNumber"",
    ""RevisionNumber"");
            ", logger);

            logger?.LogInformation("[MT-GRMS] Đã đồng bộ schema và partial unique index cho HouseholdTaxSnapshots phục vụ Supersede.");
        }
        catch (Exception ex)
        {
            throw new HouseholdTaxSnapshotSchemaException(ex);
        }
    }

    public static async Task InitializeAsync(AppDbContext context, ILogger? logger = null, bool seedSampleData = true)
    {
        if (context.Database.IsRelational())
        {
            try
            {
                if (!await context.Database.CanConnectAsync())
                {
                    logger?.LogError("❌ Không thể kết nối tới cơ sở dữ liệu PostgreSQL tại '{DataSource}'. Vui lòng bật Docker container 'mtgrms-postgres' (docker compose up -d postgres) hoặc kiểm tra dịch vụ PostgreSQL!", 
                        context.Database.GetDbConnection().DataSource);
                    return;
                }
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "❌ Không thể kết nối tới cơ sở dữ liệu PostgreSQL: {Message}. Vui lòng bật Docker container 'mtgrms-postgres' trước khi khởi động API!", ex.Message);
                logger?.LogError("❌ Không thể kết nối tới cơ sở dữ liệu PostgreSQL tại '{DataSource}'. Vui lòng bật Docker container 'mtgrms-postgres' (docker compose up -d postgres) hoặc kiểm tra dịch vụ PostgreSQL!",
                    context.Database.GetDbConnection().DataSource);
                return;
            }
        }

        var schemaTimer = Stopwatch.StartNew();
        // 0. Bổ sung các cột schema còn thiếu trên Cloud DB
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""IsPurchaseUnit"" boolean NOT NULL DEFAULT false;", logger);

        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;", logger);

        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""CostPriceAtSale"" numeric(18,4) NOT NULL DEFAULT 0.0000;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""AppliedVatRate"" numeric(5,2) NOT NULL DEFAULT 0.00;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""VatAmount"" numeric(18,2) NOT NULL DEFAULT 0.00;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""BatchCode"" character varying(100);", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""BatchID"" uuid NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""BatchExpiryDate"" timestamp without time zone NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""FefoDiscountPercent"" numeric(5,2) NOT NULL DEFAULT 0;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""IsFefoDiscountActive"" boolean NOT NULL DEFAULT false;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""FefoDiscountStartAtUtc"" timestamp with time zone NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""FefoDiscountEndAtUtc"" timestamp with time zone NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""UnitId"" uuid;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""UnitName"" character varying(50);", logger);

        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""VatDiscountAmount"" numeric(18,2) NOT NULL DEFAULT 0.00;", logger);

        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""Status"" character varying(20) NOT NULL DEFAULT 'Active';", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""RetailPrice"" numeric(18,2) NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""ZoneArea"" character varying(50) NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""RowVersion"" integer NOT NULL DEFAULT 1;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""Transfers"" ADD COLUMN IF NOT EXISTS ""RowVersion"" integer NOT NULL DEFAULT 1;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid NULL;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;", logger);
        await ExecuteSqlSafeAsync(context, @"ALTER TABLE IF EXISTS ""BranchStocks"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;", logger);

        // Đảm bảo bảng BranchProducts tồn tại
        await ExecuteSqlSafeAsync(context, @"
CREATE TABLE IF NOT EXISTS ""BranchProducts"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""BranchId"" uuid NOT NULL,
    ""ProductId"" uuid NOT NULL,
    ""SellingPriceOverride"" numeric(18,2) NULL,
    ""Status"" character varying(20) NOT NULL DEFAULT 'Active',
    ""ShelfLocation"" character varying(50) NULL,
    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp with time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false,
    ""CreatedBy"" uuid NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BranchProducts_TenantId_BranchId_ProductId""
    ON ""BranchProducts"" (""TenantId"", ""BranchId"", ""ProductId"")
    WHERE ""IsDeleted"" = false;
CREATE INDEX IF NOT EXISTS ""IX_BranchProducts_BranchId"" ON ""BranchProducts"" (""BranchId"");
CREATE INDEX IF NOT EXISTS ""IX_BranchProducts_ProductId"" ON ""BranchProducts"" (""ProductId"");
", logger);

        // Đảm bảo bảng BranchProductUnitPrices tồn tại
        await ExecuteSqlSafeAsync(context, @"
CREATE TABLE IF NOT EXISTS ""BranchProductUnitPrices"" (
    ""Id"" uuid NOT NULL PRIMARY KEY,
    ""TenantId"" character varying(50) NOT NULL,
    ""BranchProductId"" uuid NOT NULL,
    ""ProductUnitId"" uuid NOT NULL,
    ""SellingPriceOverride"" numeric(18,2) NOT NULL,
    ""CreatedAt"" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""UpdatedAt"" timestamp with time zone NULL,
    ""IsDeleted"" boolean NOT NULL DEFAULT false,
    ""CreatedBy"" uuid NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BranchProductUnitPrices_BranchProductId_ProductUnitId""
    ON ""BranchProductUnitPrices"" (""BranchProductId"", ""ProductUnitId"")
    WHERE ""IsDeleted"" = false;
CREATE INDEX IF NOT EXISTS ""IX_BranchProductUnitPrices_ProductUnitId""
    ON ""BranchProductUnitPrices"" (""ProductUnitId"");
", logger);

        // Backfill BranchProducts từ BranchStocks nếu trống (chỉ chạy khi bảng BranchStocks đã tồn tại)
        await ExecuteSqlSafeAsync(context, @"
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'BranchStocks') THEN
        INSERT INTO ""BranchProducts"" (
            ""Id"", ""TenantId"", ""BranchId"", ""ProductId"", ""SellingPriceOverride"",
            ""Status"", ""ShelfLocation"", ""CreatedAt"", ""UpdatedAt"", ""IsDeleted"", ""CreatedBy""
        )
        SELECT
            gen_random_uuid(),
            src.""TenantId"",
            src.""BranchId"",
            src.""ProductId"",
            NULL,
            'Active',
            src.""ShelfLocation"",
            CURRENT_TIMESTAMP,
            CURRENT_TIMESTAMP,
            false,
            NULL
        FROM (
            SELECT DISTINCT ON (bs.""TenantId"", bs.""BranchId"", bs.""ProductId"")
                bs.""TenantId"",
                bs.""BranchId"",
                bs.""ProductId"",
                bs.""ShelfLocation""
            FROM ""BranchStocks"" bs
            WHERE bs.""IsDeleted"" = false
        ) src
        ON CONFLICT DO NOTHING;
    END IF;
END $$;
", logger);

        // 1. Tự động áp dụng Migrations hoặc EnsureCreatedAsync để khởi tạo toàn bộ CSDL và các bảng nếu chưa có
        try
        {
            if (context.Database.IsRelational())
            {
                // Sinh toàn bộ các bảng trong model nếu chưa tồn tại (chỉ chạy khi CSDL chưa có bảng nào)
                var creator = context.Database.GetService<IDatabaseCreator>() as IRelationalDatabaseCreator;
                if (creator != null)
                {
                    try
                    {
                        var script = creator.GenerateCreateScript();
                        var safeScript = script
                            .Replace("CREATE TABLE ", "CREATE TABLE IF NOT EXISTS ")
                            .Replace("CREATE INDEX ", "CREATE INDEX IF NOT EXISTS ")
                            .Replace("CREATE UNIQUE INDEX ", "CREATE UNIQUE INDEX IF NOT EXISTS ");

                        // Chạy TỪNG câu lệnh riêng lẻ: 1 câu lỗi (vd. index trên cột chưa tồn tại ở DB cũ)
                        // không được làm hỏng toàn bộ script khiến các bảng phía sau không được tạo.
                        var statements = System.Text.RegularExpressions.Regex
                            .Split(safeScript, @";\s*\r?\n\s*\r?\n")
                            .Select(s => s.Trim())
                            .Where(s => s.Length > 0)
                            .ToList();

                        // Bước 1: tạo bảng thiếu → Bước 2: bổ sung cột thiếu ở bảng đã tồn tại → Bước 3: tạo index
                        foreach (var stmt in statements.Where(s => s.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)))
                            await ExecuteSqlSafeAsync(context, stmt.Replace("{", "{{").Replace("}", "}}"), logger);

                        await SyncMissingColumnsAsync(context, logger);

                        foreach (var stmt in statements.Where(s => !s.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)))
                            await ExecuteSqlSafeAsync(context, stmt.Replace("{", "{{").Replace("}", "}}"), logger);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Lỗi khi chạy CreateTables safe script (có thể bảng đã tồn tại).");
                    }
                }
                else
                {
                    await context.Database.EnsureCreatedAsync();
                }

                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS supplier_branch_assignments (
                            ""Id"" uuid NOT NULL PRIMARY KEY,
                            ""BranchId"" uuid NOT NULL,
                            ""SupplierId"" uuid NOT NULL,
                            ""TenantId"" text NOT NULL,
                            ""CreatedBy"" uuid,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false
                        );
                    ");
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Lỗi khi chạy SQL DDL bổ sung bảng HR");
                }

                // Tách riêng từng khối DDL độc lập để lỗi một bảng không rollback các bảng còn lại
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""ImageUrls"" text[] DEFAULT ARRAY[]::text[];
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""IsAdmin"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""IsEmailVerified"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""IsTwoFactorEnabled"" boolean NOT NULL DEFAULT false;
                        UPDATE ""Users"" SET ""IsTwoFactorEnabled"" = false WHERE ""IsTwoFactorEnabled"" IS NULL;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""MustChangePassword"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""LastLoginAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""LastLoginIp"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""SecurityStamp"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""PasswordResetOtp"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""OtpExpiry"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""RefreshToken"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""RefreshTokenExpiryTime"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""AccessFailedCount"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""LockoutEnd"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""SecurityPinHash"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""SecurityPinSalt"" text;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""FailedPinAttempts"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Users"" ADD COLUMN IF NOT EXISTS ""PinLockedUntilUtc"" timestamp without time zone;
                    ");
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Cảnh báo khi chạy DDL nâng cấp bảng Users");
                }

                // Keep the shift-closing compatibility columns in an isolated command. If a later
                // legacy DDL statement fails, checkout queries must still be able to read shifts.
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        ALTER TABLE IF EXISTS ""ShiftZReports""
                            ADD COLUMN IF NOT EXISTS ""ClosingVersion"" bigint NOT NULL DEFAULT 1;
                        ALTER TABLE IF EXISTS ""ShiftZReports""
                            ADD COLUMN IF NOT EXISTS ""DestinationFundId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports""
                            ADD COLUMN IF NOT EXISTS ""DiscrepancyReason"" character varying(500);
                    ");
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Không thể bổ sung các cột tương thích chốt ca");
                }

                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""ShiftID"" uuid;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""CashierName"" character varying(150);
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""FulfilledByCashierName"" character varying(150);
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""FulfilledAtUtc"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""Note"" character varying(1000);
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""AppliedPromotionId"" uuid;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""AppliedPromotionSummary"" character varying(300);
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""PromotionDiscountAmount"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""AppliedVoucherCode"" character varying(50);
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""VoucherDiscountAmount"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""PointsRedeemed"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""PointsDiscountAmount"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""BusinessDate"" date;
                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""BusinessDayClosingId"" uuid;
                        UPDATE ""Orders"" SET ""BusinessDate"" = (""OrderDate"" + interval '7 hours' - interval '6 hours')::date WHERE ""BusinessDate"" IS NULL;
                        ALTER TABLE IF EXISTS ""Orders"" ALTER COLUMN ""BusinessDate"" SET NOT NULL;
                        ALTER TABLE IF EXISTS ""Branches"" ADD COLUMN IF NOT EXISTS ""BusinessDayStartTime"" interval DEFAULT interval '6 hours';

                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""ProductUnitID"" uuid;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""UnitName"" character varying(50);
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""ConversionRate"" numeric(18,4) DEFAULT 1.00;
                        UPDATE ""OrderDetails"" SET ""ConversionRate"" = 1.00 WHERE ""ConversionRate"" IS NULL OR ""ConversionRate"" <= 0;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ALTER COLUMN ""ConversionRate"" SET DEFAULT 1.00;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ALTER COLUMN ""ConversionRate"" SET NOT NULL;
                        CREATE INDEX IF NOT EXISTS ""IX_OrderDetails_ProductUnitID"" ON ""OrderDetails"" (""ProductUnitID"");

                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""BranchId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TillId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ShiftCode"" text;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ShiftName"" text;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""CashierUserId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""OpenedScheduleId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ClosedScheduleId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ReceiverUserId"" text;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""PrevShiftId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""OpeningFloatExpected"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""OpeningFloat"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""OpeningDiscrepancy"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TotalCashIn"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TotalCashOut"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TotalBankRevenue"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TotalOrdersCount"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ExpectedCash"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ActualCashCounted"" numeric(18,2);
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""Discrepancy"" numeric(18,2);
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ALTER COLUMN ""Discrepancy"" DROP NOT NULL;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""RetainedFloatAmount"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""DroppedToSafeAmount"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""HandoverStatus"" integer DEFAULT 1;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""Notes"" text;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ClosingStartedByUserId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ClosingStartedAtUtc"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ClosedByUserId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ForceCloseReason"" text;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""BusinessDate"" date;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""TotalCashSales"" numeric(18,2) DEFAULT 0;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""SnapshotLocked"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""CashbookPostingStatus"" integer DEFAULT 1;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""BusinessDayClosingId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""DiscrepancyReason"" character varying(500);
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""ClosingVersion"" bigint NOT NULL DEFAULT 1;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ADD COLUMN IF NOT EXISTS ""DestinationFundId"" uuid;
                        UPDATE ""ShiftZReports"" SET ""BusinessDate"" = (""OpenedAtUtc"" + interval '7 hours' - interval '6 hours')::date WHERE ""BusinessDate"" IS NULL;
                        ALTER TABLE IF EXISTS ""ShiftZReports"" ALTER COLUMN ""BusinessDate"" SET NOT NULL;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""PostedCashbookEntryId"" uuid;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""PostedAtUtc"" timestamp without time zone;

                        CREATE TABLE IF NOT EXISTS ""BusinessDayClosings"" (
                            ""Id"" uuid NOT NULL PRIMARY KEY, ""TenantId"" text NOT NULL, ""BranchId"" uuid NOT NULL,
                            ""BusinessDate"" date NOT NULL, ""BusinessDayStartTime"" interval NOT NULL,
                            ""Status"" integer NOT NULL, ""TotalShifts"" integer NOT NULL, ""TotalOrders"" integer NOT NULL,
                            ""TotalCashSales"" numeric(18,2) NOT NULL, ""TotalBankSales"" numeric(18,2) NOT NULL,
                            ""OwnerShiftlessCashSales"" numeric(18,2) NOT NULL, ""OwnerShiftlessBankSales"" numeric(18,2) NOT NULL,
                            ""TotalCashIn"" numeric(18,2) NOT NULL, ""TotalCashOut"" numeric(18,2) NOT NULL,
                            ""TotalRetainedFloat"" numeric(18,2) NOT NULL, ""TotalDroppedToSafe"" numeric(18,2) NOT NULL,
                            ""TotalDiscrepancy"" numeric(18,2) NOT NULL, ""ClosedByUserId"" uuid NOT NULL,
                            ""ClosedAtUtc"" timestamp without time zone, ""Note"" character varying(500),
                            ""ReferenceCode"" character varying(100) NOT NULL, ""CreatedBy"" uuid,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone, ""IsDeleted"" boolean NOT NULL DEFAULT false
                        );
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BusinessDayClosings_Tenant_Branch_Date"" ON ""BusinessDayClosings"" (""TenantId"", ""BranchId"", ""BusinessDate"");
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""Version"" integer NOT NULL DEFAULT 1;
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""IsActive"" boolean NOT NULL DEFAULT true;
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""SupersedesClosingId"" uuid;
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""PreviewToken"" character varying(128) NOT NULL DEFAULT '';
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""ReopenedAtUtc"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""ReopenedByUserId"" uuid;
                        ALTER TABLE IF EXISTS ""BusinessDayClosings"" ADD COLUMN IF NOT EXISTS ""ReopenReason"" character varying(500);
                        DROP INDEX IF EXISTS ""IX_BusinessDayClosings_Tenant_Branch_Date"";
            DROP INDEX IF EXISTS ""IX_BusinessDayClosings_TenantId_BranchId_BusinessDate"";
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BusinessDayClosings_TenantId_BranchId_BusinessDate_Version"" ON ""BusinessDayClosings"" (""TenantId"", ""BranchId"", ""BusinessDate"", ""Version"");
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_BusinessDayClosings_TenantId_BranchId_BusinessDate_IsActive"" ON ""BusinessDayClosings"" (""TenantId"", ""BranchId"", ""BusinessDate"", ""IsActive"") WHERE ""IsActive"" = TRUE;

                        ALTER TABLE IF EXISTS ""ShiftZReports""
                            ADD COLUMN IF NOT EXISTS ""ParticipantsJson"" jsonb NOT NULL DEFAULT '[]'::jsonb;

                        CREATE TABLE IF NOT EXISTS ""ShiftCashMovements"" (
                            ""Id"" uuid NOT NULL PRIMARY KEY,
                            ""TenantId"" text NOT NULL,
                            ""ShiftId"" uuid NOT NULL,
                            ""MovementType"" integer NOT NULL,
                            ""Category"" integer NOT NULL,
                            ""Amount"" numeric(18,2) NOT NULL,
                            ""Reason"" character varying(500) NOT NULL,
                            ""CreatedByName"" character varying(150),
                            ""OccurredAtUtc"" timestamp without time zone NOT NULL,
                            ""CreatedBy"" uuid,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false
                        );

                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""Status"" integer DEFAULT 1;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""ApprovedBy"" text;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""ApprovedAtUtc"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""RejectionReason"" text;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""IsConfirmedByOwner"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""ShiftCashMovements"" ADD COLUMN IF NOT EXISTS ""ConfirmedByOwnerAtUtc"" timestamp without time zone;

                        CREATE TABLE IF NOT EXISTS ""PaymentTransactions"" (
                            ""Id"" uuid NOT NULL PRIMARY KEY,
                            ""TenantId"" text NOT NULL,
                            ""OrderId"" uuid NULL,
                            ""BankTransactionId"" character varying(100) NOT NULL DEFAULT '',
                            ""Gateway"" character varying(50) NOT NULL DEFAULT '',
                            ""AmountIn"" numeric(18,2) NOT NULL DEFAULT 0,
                            ""Accumulated"" numeric(18,2) NULL,
                            ""TransactionContent"" text NOT NULL DEFAULT '',
                            ""ReferenceNumber"" character varying(100) NULL,
                            ""TransactionDate"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""VerifiedBySepayApi"" boolean NOT NULL DEFAULT false,
                            ""RawPayloadJson"" text NULL,
                            ""CreatedBy"" uuid,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false
                        );

                        ALTER TABLE IF EXISTS ""Orders"" ADD COLUMN IF NOT EXISTS ""PaymentAccountId"" uuid;
                        ALTER TABLE IF EXISTS ""PaymentTransactions"" ADD COLUMN IF NOT EXISTS ""BranchId"" uuid;
                        ALTER TABLE IF EXISTS ""PaymentTransactions"" ADD COLUMN IF NOT EXISTS ""PaymentAccountId"" uuid;
                        ALTER TABLE IF EXISTS ""FinanceAccounts"" ADD COLUMN IF NOT EXISTS ""PaymentAccountId"" uuid;
                        CREATE INDEX IF NOT EXISTS ""IX_Orders_PaymentAccountId"" ON ""Orders"" (""PaymentAccountId"");
                        CREATE INDEX IF NOT EXISTS ""IX_PaymentTransactions_TenantId_BranchId_TransactionDate""
                            ON ""PaymentTransactions"" (""TenantId"", ""BranchId"", ""TransactionDate"");

                        ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""TaxCategory"" text DEFAULT 'STANDARD_1PCT';
                        ALTER TABLE IF EXISTS ""Products"" ADD COLUMN IF NOT EXISTS ""EligibleForVatReduction"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""Products"" ALTER COLUMN ""Barcode"" DROP NOT NULL;
                        ALTER TABLE IF EXISTS ""Categories"" DROP COLUMN IF EXISTS ""DisplayOrder"";
                        ALTER TABLE IF EXISTS ""Categories"" DROP COLUMN IF EXISTS ""ParentCategoryID"";
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""ProductUnits"" ADD COLUMN IF NOT EXISTS ""IsPurchaseUnit"" boolean NOT NULL DEFAULT false;

                        ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;
                        ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);
                        ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;
                        ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""BranchProductUnitPrices"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;

                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(50);
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""CreatedAt"" timestamp without time zone DEFAULT CURRENT_TIMESTAMP;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""UpdatedAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""OrderDetails"" ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean DEFAULT false;

                        ALTER TABLE IF EXISTS ""Suppliers"" DROP COLUMN IF EXISTS ""CategoryId"";
                        ALTER TABLE IF EXISTS ""Suppliers"" DROP COLUMN IF EXISTS ""CategoryCode"";
                        ALTER TABLE IF EXISTS ""SupplierDeliveryConfigs"" DROP COLUMN IF EXISTS ""LeadTimeHours"";
                        ALTER TABLE IF EXISTS ""SupplierDeliveryConfigs"" DROP COLUMN IF EXISTS ""LeadTimeDays"";
                        DROP TABLE IF EXISTS ""SupplierCategories"" CASCADE;
                        DROP TABLE IF EXISTS ""ProductCombos"";
                        DROP INDEX IF EXISTS ""IX_Products_TenantID_ProductCode"";
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Products_TenantID_ProductCode"" ON ""Products"" (""TenantID"", ""ProductCode"") WHERE ""IsDeleted"" = false;
                        DROP INDEX IF EXISTS ""IX_Products_Barcode"";
                        DROP INDEX IF EXISTS ""IX_Products_TenantID_Barcode"";
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Products_TenantID_Barcode"" ON ""Products"" (""TenantID"", ""Barcode"") WHERE ""IsDeleted"" = false AND ""Barcode"" IS NOT NULL;
                        CREATE TABLE IF NOT EXISTS ""ProductPriceHistories"" (
                            ""Id"" uuid NOT NULL PRIMARY KEY,
                            ""TenantId"" character varying(50) NOT NULL,
                            ""ProductId"" uuid NOT NULL,
                            ""BranchId"" uuid NULL,
                            ""ProductUnitId"" uuid NULL,
                            ""PriceScope"" character varying(20) NOT NULL DEFAULT 'MASTER',
                            ""PriceType"" character varying(20) NOT NULL DEFAULT 'SELLING_PRICE',
                            ""OldPrice"" numeric(18,2) NOT NULL,
                            ""NewPrice"" numeric(18,2) NOT NULL,
                            ""CostPriceSnapshot"" numeric(18,2) NULL,
                            ""IsBelowCost"" boolean NOT NULL DEFAULT false,
                            ""ManagerApprovedBy"" character varying(100) NULL,
                            ""ManagerApprovalReason"" character varying(255) NULL,
                            ""ChangedByUserId"" character varying(50) NOT NULL,
                            ""ChangedByUserName"" character varying(100) NOT NULL,
                            ""Reason"" character varying(255) NOT NULL DEFAULT 'Điều chỉnh giá bán',
                            ""CreatedBy"" uuid NULL,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone NULL,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false
                        );
                        CREATE INDEX IF NOT EXISTS ""IX_ProductPriceHistories_Tenant_Product"" ON ""ProductPriceHistories"" (""TenantId"", ""ProductId"", ""CreatedAt"" DESC);
                        CREATE INDEX IF NOT EXISTS ""IX_ProductPriceHistories_Tenant_Branch"" ON ""ProductPriceHistories"" (""TenantId"", ""BranchId"");
                    ");
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Cảnh báo khi chạy DDL nâng cấp Products/Categories/Suppliers");
                }

                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceDescriptor"" text;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceImageUrls"" text;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceRegisteredAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckInFaceImageUrl"" text;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckOutFaceImageUrl"" text;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckInMethod"" text;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckOutMethod"" text;
                    ");
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Cảnh báo khi chạy DDL nâng cấp Employees/EmployeeSchedules");
                }

                // 2. Bảng Danh mục ca làm việc (ShiftConfigs)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""ShiftConfigs"" (
                            ""ShiftConfigID"" uuid NOT NULL PRIMARY KEY,
                            ""TenantID"" character varying(50) NOT NULL,
                            ""BranchID"" uuid NOT NULL,
                            ""ShiftCode"" character varying(30) NOT NULL,
                            ""ShiftName"" character varying(100) NOT NULL,
                            ""StartTime"" time without time zone NOT NULL,
                            ""EndTime"" time without time zone NOT NULL,
                            ""DurationHours"" numeric(4,2) NOT NULL DEFAULT 4.00,
                            ""IsCheckInNextDay"" boolean NOT NULL DEFAULT false,
                            ""BranchIds"" character varying(2000),
                            ""Description"" character varying(255),
                            ""IsActive"" boolean NOT NULL DEFAULT true,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false,
                            ""CreatedBy"" uuid
                        );
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ShiftConfigs_TenantID_BranchID_ShiftCode"" 
                        ON ""ShiftConfigs"" (""TenantID"", ""BranchID"", ""ShiftCode"") WHERE ""IsDeleted"" = false;
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "ShiftConfigs DDL warning"); }

                // 3. Bảng Hồ sơ nhân viên (Employees)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""Employees"" (
                            ""EmployeeID"" uuid NOT NULL PRIMARY KEY,
                            ""TenantID"" character varying(50) NOT NULL,
                            ""BranchID"" uuid NOT NULL,
                            ""UserID"" character varying(50),
                            ""EmployeeCode"" character varying(30) NOT NULL,
                            ""FullName"" character varying(100) NOT NULL,
                            ""CitizenId"" character varying(20) NOT NULL,
                            ""DateOfBirth"" timestamp without time zone,
                            ""Gender"" character varying(10),
                            ""Phone"" character varying(20) NOT NULL,
                            ""Email"" character varying(100),
                            ""Address"" character varying(255),
                            ""StartDate"" timestamp without time zone,
                            ""Note"" character varying(500),
                            ""AvatarUrl"" character varying(255),
                            ""OtWeekday"" character varying(20),
                            ""OtSunday"" character varying(20),
                            ""SalaryType"" character varying(30) NOT NULL DEFAULT 'monthly',
                            ""BaseRate"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""BankAccountNumber"" character varying(30),
                            ""BankName"" character varying(100),
                            ""BankAccountHolder"" character varying(100),
                            ""DebtAmount"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""Status"" character varying(30) NOT NULL DEFAULT 'active',
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false,
                            ""CreatedBy"" uuid
                        );
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Employees_TenantID_CitizenId"" 
                        ON ""Employees"" (""TenantID"", ""CitizenId"") WHERE ""IsDeleted"" = false;
                        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Employees_TenantID_EmployeeCode"" 
                        ON ""Employees"" (""TenantID"", ""EmployeeCode"") WHERE ""IsDeleted"" = false;
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "Employees DDL warning"); }

                // 4. Bảng Phụ cấp nhân viên (EmployeeAllowances)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""EmployeeAllowances"" (
                            ""AllowanceID"" uuid NOT NULL PRIMARY KEY,
                            ""TenantID"" character varying(50) NOT NULL,
                            ""EmployeeID"" uuid NOT NULL,
                            ""Name"" character varying(100) NOT NULL,
                            ""Amount"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false,
                            ""CreatedBy"" uuid
                        );
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "EmployeeAllowances DDL warning"); }

                // 6. Bảng Phiếu lương (Payslips)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""Payslips"" (
                            ""PayslipID"" uuid NOT NULL PRIMARY KEY,
                            ""TenantId"" character varying(64) NOT NULL,
                            ""BranchID"" uuid NOT NULL,
                            ""EmployeeID"" uuid NOT NULL,
                            ""CashbookEntryId"" uuid,
                            ""CashbookVoucherCode"" character varying(50),
                            ""PayslipCode"" character varying(50) NOT NULL,
                            ""PeriodMonth"" character varying(7) NOT NULL,
                            ""SalaryType"" character varying(30) NOT NULL DEFAULT 'MONTHLY',
                            ""BaseRate"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""StandardDays"" numeric(5,2) NOT NULL DEFAULT 26.00,
                            ""StandardDayHours"" numeric(5,2) NOT NULL DEFAULT 8.00,
                            ""WorkedDays"" numeric(5,2) NOT NULL DEFAULT 0.00,
                            ""TotalWorkHours"" numeric(7,2) NOT NULL DEFAULT 0.00,
                            ""TotalShifts"" integer NOT NULL DEFAULT 0,
                            ""OtHours"" numeric(5,2) NOT NULL DEFAULT 0.00,
                            ""PaidLeaveDays"" numeric(5,2) NOT NULL DEFAULT 0.00,
                            ""UnpaidLeaveDays"" numeric(5,2) NOT NULL DEFAULT 0.00,
                            ""TotalLateMinutes"" integer NOT NULL DEFAULT 0,
                            ""TotalEarlyLeaveMinutes"" integer NOT NULL DEFAULT 0,
                            ""BaseSalaryEarned"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""OvertimePay"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""TotalAllowance"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""AllowancesDetailJson"" text,
                            ""TotalEarnings"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""AdvanceDeduction"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""RemainingDebt"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""SocialInsurance"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""TotalDeductions"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""NetSalary"" numeric(18,2) NOT NULL DEFAULT 0.00,
                            ""Status"" character varying(30) NOT NULL DEFAULT 'DRAFT',
                            ""PaymentMethod"" character varying(30) NOT NULL DEFAULT 'CASH',
                            ""PaidAt"" timestamp without time zone,
                            ""PaidBy"" character varying(100),
                            ""BankAccountNumber"" character varying(30),
                            ""BankName"" character varying(100),
                            ""BankAccountHolder"" character varying(100),
                            ""Note"" character varying(500),
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false,
                            ""CreatedBy"" uuid
                        );
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""TenantId"" character varying(64);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""TenantID"" character varying(64);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""BranchID"" uuid;
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""PeriodMonth"" character varying(7);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""UnpaidLeaveDays"" numeric(5,2) DEFAULT 0.00;
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""CashbookEntryId"" uuid;

                        DO $$
                        BEGIN
                            IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Payslips' AND column_name = 'BranchID') THEN
                                IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Payslips' AND column_name = 'TenantId') THEN
                                    CREATE INDEX IF NOT EXISTS ""IX_Payslips_TenantId_BranchID_PeriodMonth"" ON ""Payslips"" (""TenantId"", ""BranchID"", ""PeriodMonth"");
                                ELSIF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'Payslips' AND column_name = 'TenantID') THEN
                                    CREATE INDEX IF NOT EXISTS ""IX_Payslips_TenantID_BranchID_PeriodMonth"" ON ""Payslips"" (""TenantID"", ""BranchID"", ""PeriodMonth"");
                                END IF;
                            END IF;
                        END $$;
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "Payslips DDL warning"); }

                // 7. Bảng Lịch phân ca & Chấm công (EmployeeSchedules)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        CREATE TABLE IF NOT EXISTS ""EmployeeSchedules"" (
                            ""ScheduleID"" uuid NOT NULL PRIMARY KEY,
                            ""TenantId"" character varying(50) NOT NULL,
                            ""BranchID"" uuid NOT NULL,
                            ""EmployeeID"" uuid NOT NULL,
                            ""ShiftConfigID"" uuid,
                            ""PayslipID"" uuid,
                            ""WorkDate"" date NOT NULL,
                            ""ShiftCode"" character varying(30) NOT NULL,
                            ""ShiftName"" character varying(100) NOT NULL,
                            ""PlannedStartTime"" time without time zone NOT NULL DEFAULT '08:00:00',
                            ""PlannedEndTime"" time without time zone NOT NULL DEFAULT '17:00:00',
                            ""DurationHours"" numeric(4,2) NOT NULL DEFAULT 4.00,
                            ""IsCheckInNextDay"" boolean NOT NULL DEFAULT false,
                            ""CheckInTime"" timestamp without time zone,
                            ""CheckInMethod"" character varying(30),
                            ""CheckInFaceImageUrl"" character varying(255),
                            ""FaceMatchScore"" numeric(5,2),
                            ""CheckOutTime"" timestamp without time zone,
                            ""CheckOutMethod"" character varying(30),
                            ""CheckOutFaceImageUrl"" character varying(255),
                            ""LateMinutes"" integer NOT NULL DEFAULT 0,
                            ""EarlyLeaveMinutes"" integer NOT NULL DEFAULT 0,
                            ""OvertimeMinutes"" integer NOT NULL DEFAULT 0,
                            ""ActualWorkHours"" numeric(4,2) NOT NULL DEFAULT 0.00,
                            ""Status"" character varying(30) NOT NULL DEFAULT 'draft',
                            ""ApprovalType"" character varying(30),
                            ""ApprovalStatus"" character varying(30) NOT NULL DEFAULT 'NONE',
                            ""ApprovalReason"" character varying(255),
                            ""ApprovedBy"" character varying(100),
                            ""ApprovedAt"" timestamp without time zone,
                            ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
                            ""UpdatedAt"" timestamp without time zone,
                            ""IsDeleted"" boolean NOT NULL DEFAULT false,
                            ""CreatedBy"" uuid
                        );
                        CREATE INDEX IF NOT EXISTS ""IX_EmployeeSchedules_TenantId_BranchID_WorkDate"" 
                        ON ""EmployeeSchedules"" (""TenantId"", ""BranchID"", ""WorkDate"");
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "EmployeeSchedules DDL warning"); }

                // 8. Bổ sung các cột mới cho các bảng HR hiện hữu (nếu đã có bảng từ trước)
                try
                {
                    await context.Database.ExecuteSqlRawAsync(@"
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""Address"" character varying(255);
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""Note"" character varying(500);
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""OtSunday"" character varying(20);
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""OtWeekday"" character varying(20);
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""StartDate"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""DateOfBirth"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""AvatarUrl"" character varying(500);
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceDescriptor"" text;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceImageUrls"" text;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""FaceRegisteredAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""Employees"" ADD COLUMN IF NOT EXISTS ""DebtAmount"" numeric(18,2) DEFAULT 0;

                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""BranchID"" uuid;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ShiftConfigID"" uuid;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""PayslipID"" uuid;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""DurationHours"" numeric(4,2) DEFAULT 4.00;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckInTime"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckInMethod"" character varying(30);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckInFaceImageUrl"" character varying(255);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""FaceMatchScore"" numeric(5,2);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckOutTime"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckOutMethod"" character varying(30);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CheckOutFaceImageUrl"" character varying(255);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""LateMinutes"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ActualWorkHours"" numeric(4,2) DEFAULT 0.00;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""IsLeave"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""IsPaidLeave"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ApprovalType"" character varying(30);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ApprovalStatus"" character varying(30) DEFAULT 'NONE';
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ApprovalReason"" character varying(255);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""EvidenceImageUrl"" character varying(255);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ApprovedBy"" character varying(100);
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""EarlyLeaveMinutes"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""OvertimeMinutes"" integer DEFAULT 0;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""IsCheckInNextDay"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""TenantId"" text;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""CreatedBy"" uuid;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""ApprovedAt"" timestamp without time zone;
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""PlannedStartTime"" time without time zone DEFAULT '08:00:00';
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" ADD COLUMN IF NOT EXISTS ""PlannedEndTime"" time without time zone DEFAULT '17:00:00';
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" DROP COLUMN IF EXISTS ""AllowedCheckInStart"";
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" DROP COLUMN IF EXISTS ""AllowedCheckInEnd"";
                        ALTER TABLE IF EXISTS ""EmployeeSchedules"" DROP COLUMN IF EXISTS ""EvidenceImageUrl"";

                        ALTER TABLE IF EXISTS ""ShiftConfigs"" ADD COLUMN IF NOT EXISTS ""BranchIds"" character varying(2000);
                        ALTER TABLE IF EXISTS ""ShiftConfigs"" ADD COLUMN IF NOT EXISTS ""IsCheckInNextDay"" boolean DEFAULT false;
                        ALTER TABLE IF EXISTS ""ShiftConfigs"" DROP COLUMN IF EXISTS ""AllowedCheckInStart"";
                        ALTER TABLE IF EXISTS ""ShiftConfigs"" DROP COLUMN IF EXISTS ""AllowedCheckInEnd"";

                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""EvidenceImageUrl"";
                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""SwapType"";
                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""TargetEmployeeID"";
                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""TargetScheduleID"";
                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""PeerConfirmed"";
                        ALTER TABLE IF EXISTS ""ScheduleApprovalRequests"" DROP COLUMN IF EXISTS ""PeerConfirmedAt"";

                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""UnpaidLeaveDays"" numeric(5,2) DEFAULT 0.00;
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""CashbookEntryId"" uuid;
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""CashbookVoucherCode"" character varying(50);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""PaidBy"" character varying(100);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""BankAccountNumber"" character varying(30);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""BankName"" character varying(100);
                        ALTER TABLE IF EXISTS ""Payslips"" ADD COLUMN IF NOT EXISTS ""BankAccountHolder"" character varying(100);
                    ");
                }
                catch (Exception ex) { logger?.LogWarning(ex, "HR Column Alter DDL warning"); }

                try
                {
                    await EnsureSupplierDispatchSchemaAsync(context, logger);
                    await EnsureBranchColumnsAsync(context, logger);
                    await EnsureTenantSubscriptionColumnsAsync(context, logger);
                    await EnsureBranchProductsSchemaAsync(context, logger);
                    await EnsureStocktakesSchemaAsync(context, logger);
                    await EnsureSupplierExchangeSchemaAsync(context, logger);
                    await EnsureWeightRepackSchemaAsync(context, logger);
                    await EnsureMissingModelSchemaAsync(context, logger);
                    await EnsureHouseholdTaxSnapshotSchemaAsync(context, logger);
                }
                catch (Exception ex)
                {
                    if (ex is HouseholdTaxSnapshotSchemaException) throw;
                    logger?.LogError(ex, "Lỗi khi chạy EnsureSupplierDispatchSchemaAsync / EnsureBranchColumnsAsync");
                }

                await ApplyLegacyMergesAsync(context);
                try
                {
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddExpenseVoucherDueDate.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddTaxFilingConfirmations.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchConversionRulesAndNotifications.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.RemoveGoodsReceiptFreight.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.ScheduleFefoDiscounts.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchProductAllowedSupplierIds.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddProductImageUrlsJson.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddBranchProductProcessedPrice.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.AddSupplierPoModificationRules.UpSql);
                    await context.Database.ExecuteSqlRawAsync(Migrations.MakeSupplierReturnGoodsReceiptNullable.UpSql);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("MERGE_SCHEMA_FAILED: Không thể nâng cấp schema phiếu chi, hồ sơ thuế, chi nhánh, thông báo hoặc GRN cost.", ex);
                }
                try
                {
                    var migrations = context.Database.GetMigrations();
                    foreach (var m in migrations)
                    {
                        await context.Database.ExecuteSqlRawAsync(
                            "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({0}, '8.0.11') ON CONFLICT DO NOTHING;",
                            m);
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Không thể ghi nhận lịch sử migration vào __EFMigrationsHistory.");
                }
            }
            else
            {
                await context.Database.EnsureCreatedAsync();
            }

        }
        catch (Exception ex)
        {
            if (ex is HouseholdTaxSnapshotSchemaException ||
                ex is InvalidOperationException && ex.Message.StartsWith("MERGE_SCHEMA_FAILED:", StringComparison.Ordinal))
                throw;
            logger?.LogWarning(ex, "Lỗi trong quá trình kiểm tra cấu trúc CSDL hoặc migrations (bỏ qua nếu bảng đã tồn tại).");
        }

        if (context.Database.IsNpgsql())
        {
            await WalletTopupSchemaMigration.ApplyAsync(context);
        }

        schemaTimer.Stop();
        logger?.LogInformation("Database schema initialization phase completed in {ElapsedMilliseconds} ms.", schemaTimer.ElapsedMilliseconds);
        if (!seedSampleData)
        {
            logger?.LogInformation("SeedSampleData=false — chỉ đồng bộ schema, bỏ qua nạp dữ liệu mẫu.");
            return;
        }

        var seedTimer = Stopwatch.StartNew();
        await SeedDemoAsync(context);
        logger?.LogInformation("Scenario demo seed completed in {ElapsedMilliseconds} ms.", seedTimer.ElapsedMilliseconds);
    }

    internal static async Task ApplyLegacyMergesAsync(AppDbContext context)
    {
        const string shiftMergeId = "20261118170000_MergeShiftParticipationIntoZReport";
        const string financeMergeId = "20261118180000_ExpandFinancePaymentAccountMerge";
        const string dropLegacyTablesId = "20261118190000_DropLegacyPaymentAccountTables";

        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            await context.Database.ExecuteSqlRawAsync("""
                SELECT pg_advisory_xact_lock(164711, 2);
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" varchar(150) NOT NULL PRIMARY KEY,
                    "ProductVersion" varchar(32) NOT NULL
                );
                """);
            var applied = await context.Database.GetAppliedMigrationsAsync();
            if (!applied.Contains(shiftMergeId))
            {
                if (await HasLegacyTablesAsync(context, "ShiftParticipants", "ShiftCloseConfirmations"))
                    await context.Database.ExecuteSqlRawAsync(Migrations.MergeShiftParticipationIntoZReport.MergeSql);
                await RecordMigrationAsync(context, shiftMergeId);
            }

            if (!applied.Contains(financeMergeId))
            {
                if (await HasLegacyTablesAsync(context, "StorePaymentConfigs", "PaymentAccounts", "BranchPaymentAccounts"))
                    await context.Database.ExecuteSqlRawAsync(Migrations.ExpandFinancePaymentAccountMerge.MergeSql);
                await RecordMigrationAsync(context, financeMergeId);
            }

            if (!applied.Contains(dropLegacyTablesId))
            {
                await context.Database.ExecuteSqlRawAsync(Migrations.DropLegacyPaymentAccountTables.DropSql);
                await RecordMigrationAsync(context, dropLegacyTablesId);
            }

            if (!applied.Contains(Migrations.MergeBranchAttendancePoliciesIntoBranches.MigrationId))
            {
                await context.Database.ExecuteSqlRawAsync(Migrations.MergeBranchAttendancePoliciesIntoBranches.UpSql);
                await RecordMigrationAsync(context, Migrations.MergeBranchAttendancePoliciesIntoBranches.MigrationId);
            }

            await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
            throw new InvalidOperationException("MERGE_SCHEMA_FAILED: Không thể chuyển dữ liệu chốt ca, tài khoản thanh toán hoặc chính sách chấm công cũ.", ex);
        }
    }

    private static async Task<bool> HasLegacyTablesAsync(AppDbContext context, params string[] names)
    {
        var count = await context.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM information_schema.tables
            WHERE table_schema = current_schema() AND table_type = 'BASE TABLE' AND table_name = ANY({names})
            """).SingleAsync();
        if (count == 0) return false;
        if (count != names.Length)
            throw new InvalidOperationException($"Nhóm bảng cũ chưa đầy đủ: {string.Join(", ", names)}.");
        return true;
    }

    private static Task<int> RecordMigrationAsync(AppDbContext context, string id) => context.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ({id}, '8.0.11') ON CONFLICT DO NOTHING;
        """);

    private record Scenario(string Key, string Name, string? Plan, int Branches, string State, int DaysLeft);
    private static readonly Scenario[] Scenarios =
    [
        new("new", "Demo - Chưa đăng ký gói", null, 1, "NO_PLAN", 0),
        new("trial", "Demo - Dùng thử 3 ngày", "TRIAL", 1, "TRIAL", 3),
        new("standard", "Demo - Tạp hóa Việt một cửa hàng", "STANDARD", 1, "ACTIVE", 30),
        new("pro", "Demo - Chuỗi Việt hai chi nhánh", "PRO", 2, "ACTIVE", 90),
        new("pro-extra", "Demo - Chuỗi Việt ba chi nhánh", "PRO", 3, "ACTIVE", 365),
        new("expiring", "Demo - Gói sắp hết hạn", "STANDARD", 1, "ACTIVE", 2),
        new("grace", "Demo - Gói đang ân hạn", "STANDARD", 1, "EXPIRED", -2),
        new("locked", "Demo - Cửa hàng bị khóa", "PRO", 2, "EXPIRED", -10)
    ];

    public static async Task ResetDemoAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.IsNpgsql())
            throw new InvalidOperationException("Reset demo yêu cầu PostgreSQL.");

        var target = new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString);
        if (target.Database != "mtgrms_demo" ||
            target.Host is not ("localhost" or "127.0.0.1" or "::1"))
            throw new InvalidOperationException("Reset chỉ hỗ trợ database mtgrms_demo trên PostgreSQL local.");

        var schema = db.Database.GenerateCreateScript();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(72126351);", ct);
        await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public; SET LOCAL search_path = public;", ct);
        await db.Database.ExecuteSqlRawAsync(schema.Replace("{", "{{").Replace("}", "}}"), ct);
        await SeedDemoCoreAsync(db, ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task SeedDemoAsync(AppDbContext db, CancellationToken ct = default)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(72126351);", ct);
        await SeedDemoCoreAsync(db, ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    private static async Task SeedDemoCoreAsync(AppDbContext db, CancellationToken ct)
    {
        await SeedPlansAsync(db, ct);
        await SeedAdminAsync(db, ct);
        for (var index = 0; index < Scenarios.Length; index++)
        {
            var scenario = Scenarios[index];
            var tenantId = "thviet-demo-" + scenario.Key;
            // A complete scenario is committed atomically. Preserve subsequent demo edits and dates.
            if (await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == tenantId, ct)) continue;
            await SeedScenarioAsync(db, scenario, index + 1, tenantId, ct);
        }
        await db.SaveChangesAsync(ct);
        await SeedDemoReceivingAsync(db, ct);
        await SeedDemoFinanceTaxAndPayrollAsync(db, ct);
    }

    private static async Task SeedDemoFinanceTaxAndPayrollAsync(AppDbContext db, CancellationToken ct)
    {
        var applicationServices = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        var hashService = applicationServices?.GetService(typeof(IAuditHashService)) as IAuditHashService;
        var today = OrderMatrixRules.GetVietnamNow().Date;
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);
        var prevMonthStart = currentMonthStart.AddMonths(-1);
        var yearStart = new DateTime(today.Year, 1, 1);
        var timestampKind = db.Database.IsNpgsql() && db.Model.FindEntityType(typeof(CashbookEntry))!
            .FindProperty(nameof(CashbookEntry.OccurredAtUtc))!.GetColumnType() == "timestamp without time zone"
            ? DateTimeKind.Unspecified
            : DateTimeKind.Utc;

        DateTime AsDbTime(DateTime dt) => DateTime.SpecifyKind(dt, timestampKind);

        foreach (var scenario in Scenarios.Where(s => s.State != "NO_PLAN"))
        {
            var tenantId = "thviet-demo-" + scenario.Key;
            var tag = scenario.Key.ToUpperInvariant();
            var openingBankCode = $"DM-{tag}-VON-BANK";
            if (await db.CashbookEntries.IgnoreQueryFilters().AnyAsync(e => e.TenantId == tenantId && e.EntryCode == openingBankCode, ct))
                continue;

            var branches = await db.Branches.IgnoreQueryFilters()
                .Where(b => b.TenantId == tenantId && b.IsActive && !b.IsDeleted)
                .OrderByDescending(b => b.IsHeadquarter).ThenBy(b => b.BranchCode)
                .ToListAsync(ct);
            if (branches.Count == 0) continue;

            var hqBranch = branches[0];
            var accounts = await db.FinanceAccounts.IgnoreQueryFilters()
                .Where(a => a.TenantId == tenantId && !a.IsDeleted)
                .ToListAsync(ct);

            var bankByBranch = new Dictionary<Guid, FinanceAccount>();
            var safeByBranch = new Dictionary<Guid, FinanceAccount>();
            var tillByBranch = new Dictionary<Guid, FinanceAccount>();
            var lastHashByAccount = new Dictionary<Guid, string>();

            foreach (var (branch, bIdx) in branches.Select((b, i) => (b, i + 1)))
            {
                var till = accounts.FirstOrDefault(a => a.BranchId == branch.Id && a.AccountType == FinanceAccountType.Till);
                if (till == null)
                {
                    till = new FinanceAccount
                    {
                        TenantId = tenantId, BranchId = branch.Id,
                        AccountType = FinanceAccountType.Till, AccountName = $"Két tiền mặt tại quầy - CN{bIdx}"
                    };
                    db.FinanceAccounts.Add(till);
                }

                var safe = accounts.FirstOrDefault(a => a.BranchId == branch.Id && a.AccountType == FinanceAccountType.Safe);
                if (safe == null)
                {
                    safe = new FinanceAccount
                    {
                        TenantId = tenantId, BranchId = branch.Id,
                        AccountType = FinanceAccountType.Safe, AccountName = $"Két sắt cửa hàng - CN{bIdx}"
                    };
                    db.FinanceAccounts.Add(safe);
                }

                var bank = accounts.FirstOrDefault(a => a.BranchId == branch.Id && a.AccountType == FinanceAccountType.Bank);
                if (bank == null)
                {
                    bank = new FinanceAccount
                    {
                        TenantId = tenantId, BranchId = branch.Id,
                        AccountType = FinanceAccountType.Bank,
                        AccountName = $"Vietcombank Kinh doanh - CN{bIdx}",
                        BankName = "Vietcombank", BankCode = "VCB",
                        AccountNumber = $"102888{bIdx:00}9999",
                        AccountHolderName = "HO KINH DOANH THVIET",
                        IsDefaultForVietQr = bIdx == 1
                    };
                    db.FinanceAccounts.Add(bank);
                }

                tillByBranch[branch.Id] = till;
                safeByBranch[branch.Id] = safe;
                bankByBranch[branch.Id] = bank;
                lastHashByAccount[till.Id] = "GENESIS_HASH";
                lastHashByAccount[safe.Id] = "GENESIS_HASH";
                lastHashByAccount[bank.Id] = "GENESIS_HASH";
            }

            CashbookEntry AddCashbook(
                FinanceAccount account, Guid branchId, DateTime utcTime, string entryCode,
                CashbookEntryType type, decimal amount, string sourceType, string category,
                FinancialNature nature, CashbookTaxTreatment treatment, string description,
                string reference, Guid? sourceId = null)
            {
                account.CurrentBalance += type == CashbookEntryType.Receipt ? amount : -amount;
                var occurredAt = AsDbTime(utcTime);
                var entry = new CashbookEntry
                {
                    TenantId = tenantId, AccountId = account.Id, AccountType = account.AccountType, BranchId = branchId,
                    EntryCode = entryCode, EntryType = type, Amount = amount, BalanceAfter = account.CurrentBalance,
                    SourceType = sourceType, CategoryCode = category, FinancialNature = nature, TaxTreatment = treatment,
                    SourceId = sourceId, Description = description, ReferenceCode = reference,
                    OccurredAtUtc = occurredAt, CreatedAt = occurredAt
                };
                var prevHash = lastHashByAccount.GetValueOrDefault(account.Id, "GENESIS_HASH");
                entry.AuditHash = hashService?.ComputeEntryHash(prevHash, entry) ?? string.Empty;
                lastHashByAccount[account.Id] = entry.AuditHash;
                db.CashbookEntries.Add(entry);
                return entry;
            }

            void AddPaidExpenseWithCashbook(
                FinanceAccount account, Guid branchId, DateTime utcTime, string voucherCode,
                string beneficiary, string category, decimal amount, string description,
                string? invoiceNo = null, string? sellerTaxCode = null)
            {
                var occurredAt = AsDbTime(utcTime);
                var voucher = new ExpenseVoucher
                {
                    TenantId = tenantId, BranchId = branchId, VoucherCode = voucherCode,
                    BeneficiaryName = beneficiary, Category = category, Amount = amount,
                    Status = ExpenseVoucherStatus.Paid, Nature = FinancialNature.OperatingExpense,
                    PaymentSourceType = account.AccountType, PaymentSourceAccountId = account.Id,
                    IsTaxDeductible = true, InvoiceNumber = invoiceNo, SellerTaxCode = sellerTaxCode,
                    IsSettled = true, ExpenseDate = occurredAt, PaidAtUtc = occurredAt,
                    ApprovedAtUtc = occurredAt, CreatedAt = occurredAt, Note = description
                };
                db.ExpenseVouchers.Add(voucher);
                AddCashbook(
                    account, branchId, utcTime, "CB-" + voucherCode, CashbookEntryType.Payment,
                    amount, "EXPENSE", "EXPENSE", FinancialNature.OperatingExpense,
                    CashbookTaxTreatment.DeductibleExpense, description, voucherCode, voucher.Id);
            }

            // 1. Nộp vốn lưu động đầu kỳ cho tất cả chi nhánh
            var openingTime = today.Month > 1 ? yearStart.AddHours(2) : prevMonthStart.AddHours(2);
            foreach (var (branch, bIdx) in branches.Select((b, i) => (b, i + 1)))
            {
                AddCashbook(
                    bankByBranch[branch.Id], branch.Id, openingTime.AddMinutes(bIdx),
                    bIdx == 1 ? openingBankCode : $"{openingBankCode}-{bIdx}",
                    CashbookEntryType.Receipt, 220_000_000m, "MANUAL", "OWNER_DEPOSIT",
                    FinancialNature.OwnerDeposit, CashbookTaxTreatment.NonTaxableReceipt,
                    $"Chủ hộ nộp vốn lưu động đầu kỳ vào TK ngân hàng CN{bIdx}", $"GV-{tag}-B{bIdx}");
                AddCashbook(
                    safeByBranch[branch.Id], branch.Id, openingTime.AddMinutes(10 + bIdx),
                    $"DM-{tag}-VON-SAFE-{bIdx}",
                    CashbookEntryType.Receipt, 45_000_000m, "MANUAL", "OWNER_DEPOSIT",
                    FinancialNature.OwnerDeposit, CashbookTaxTreatment.NonTaxableReceipt,
                    $"Nộp quỹ tiền mặt dự phòng đầu kỳ két sắt CN{bIdx}", $"GV-{tag}-S{bIdx}");
                AddCashbook(
                    tillByBranch[branch.Id], branch.Id, openingTime.AddMinutes(20 + bIdx),
                    $"DM-{tag}-VON-TILL-{bIdx}",
                    CashbookEntryType.Receipt, 5_000_000m, "SHIFT_OPENING_FLOAT", "SHIFT_OPENING_FLOAT",
                    FinancialNature.InternalTransfer, CashbookTaxTreatment.InternalTransfer,
                    $"Tiền lẻ đầu ca tại quầy thu ngân CN{bIdx}", $"CA-{tag}-{bIdx}");
            }

            // 2. Doanh thu hợp đồng bán sỉ & chi phí vận hành từ đầu năm đến tháng hiện tại (đảm bảo tổng doanh thu năm > 1 tỷ đồng)
            var monthsInYear = Math.Max(1, today.Month);
            var targetAnnualOffPosPerBranch = branches.Count switch
            {
                1 => 1_280_000_000m,
                2 => 820_000_000m,   // 2 CN = 1.64 tỷ + ~170tr POS ≈ 1.81 tỷ
                _ => 720_000_000m    // 3 CN = 2.16 tỷ + ~250tr POS ≈ 2.41 tỷ
            };
            var monthlyOffPosPerBranch = Math.Round(targetAnnualOffPosPerBranch / (monthsInYear * 100_000m), 0, MidpointRounding.AwayFromZero) * 100_000m;

            for (var month = 1; month <= today.Month; month++)
            {
                var mStart = new DateTime(today.Year, month, 1);
                var maxDay = month == today.Month ? Math.Max(1, today.Day - 1) : 26;
                var dRent = Math.Min(2, maxDay);
                var dSale1 = Math.Min(5, maxDay);
                var dUtil = Math.Min(10, maxDay);
                var dShip = Math.Min(14, maxDay);
                var dSale2 = Math.Min(18, maxDay);
                var dPack = Math.Min(21, maxDay);

                foreach (var (branch, bIdx) in branches.Select((b, i) => (b, i + 1)))
                {
                    var bank = bankByBranch[branch.Id];
                    var safe = safeByBranch[branch.Id];
                    var prefix = $"DM-{tag}-{mStart:yyyyMM}-CN{bIdx}";
                    var batch1 = Math.Round(monthlyOffPosPerBranch * 0.58m / 10_000m, 0) * 10_000m;
                    var batch2 = monthlyOffPosPerBranch - batch1;

                    AddCashbook(
                        bank, branch.Id, mStart.AddDays(dSale1 - 1).AddHours(3),
                        prefix + "-THU-SI1", CashbookEntryType.Receipt, batch1,
                        "MANUAL", "OFF_POS_SALE", FinancialNature.OtherIncome, CashbookTaxTreatment.TaxableRevenue,
                        $"Thu tiền giao hàng tạp hóa hợp đồng đại lý đợt 1 ({mStart:MM/yyyy}) - CN{bIdx}",
                        $"HD-SI1-{mStart:yyyyMM}-{bIdx}");

                    AddCashbook(
                        bank, branch.Id, mStart.AddDays(dSale2 - 1).AddHours(4),
                        prefix + "-THU-SI2", CashbookEntryType.Receipt, batch2,
                        "MANUAL", "OFF_POS_SALE", FinancialNature.OtherIncome, CashbookTaxTreatment.TaxableRevenue,
                        $"Thu tiền cung ứng nhu yếu phẩm bếp ăn & tạp hóa đợt 2 ({mStart:MM/yyyy}) - CN{bIdx}",
                        $"HD-SI2-{mStart:yyyyMM}-{bIdx}");

                    // Chi phí hợp lý có hóa đơn chuyển khoản qua Ngân hàng (theo Điều 6 NĐ 68/2026)
                    var stockPurchaseCost = Math.Round(monthlyOffPosPerBranch * 0.68m / 10_000m, 0) * 10_000m;
                    AddPaidExpenseWithCashbook(
                        bank, branch.Id, mStart.AddDays(dSale1 - 1).AddHours(5),
                        prefix + "-NHAP-SI", "Công ty CP Phân Phối Tiêu Dùng Việt", "Nhập hàng hợp đồng",
                        stockPurchaseCost, $"Thanh toán chuyển khoản lô hàng cung ứng sỉ tháng {mStart:MM/yyyy} - CN{bIdx}",
                        $"VAT-NH-{mStart:yyyyMM}{bIdx:00}", "0102345678");

                    AddPaidExpenseWithCashbook(
                        bank, branch.Id, mStart.AddDays(dRent - 1).AddHours(2),
                        prefix + "-THUE-MB", "Công ty Quản lý Bất động sản Đô Thị", "Thuê mặt bằng",
                        15_000_000m, $"Chuyển khoản tiền thuê mặt bằng cửa hàng tháng {mStart:MM/yyyy} - CN{bIdx}",
                        $"VAT-MB-{mStart:yyyyMM}{bIdx:00}", "0105566778");

                    AddPaidExpenseWithCashbook(
                        bank, branch.Id, mStart.AddDays(dUtil - 1).AddHours(3),
                        prefix + "-DIEN-NUOC", "Tổng công ty Điện lực & Nước sạch", "Điện nước & Internet",
                        3_200_000m, $"Thanh toán hóa đơn điện, nước, cáp quang tháng {mStart:MM/yyyy} - CN{bIdx}",
                        $"VAT-DN-{mStart:yyyyMM}{bIdx:00}", "0100100079");

                    AddPaidExpenseWithCashbook(
                        bank, branch.Id, mStart.AddDays(dShip - 1).AddHours(6),
                        prefix + "-VAN-CHUYEN", "Công ty Vận tải Nhanh Bắc Nam", "Vận chuyển",
                        5_500_000m, $"Chuyển khoản cước vận chuyển & giao hàng tháng {mStart:MM/yyyy} - CN{bIdx}",
                        $"VAT-VC-{mStart:yyyyMM}{bIdx:00}", "0107788990");

                    AddPaidExpenseWithCashbook(
                        safe, branch.Id, mStart.AddDays(dPack - 1).AddHours(7),
                        prefix + "-BAO-BI", "Cửa hàng Bao bì Sinh học Xanh", "Vật tư cửa hàng",
                        950_000m, $"Chi tiền mặt mua túi sinh học, giấy in nhiệt quầy POS ({mStart:MM/yyyy}) - CN{bIdx}",
                        $"BL-{mStart:yyyyMM}{bIdx:00}", "0109988776");
                }
            }

            // Rút vốn chủ hộ mẫu (loại trừ khỏi chi phí thuế)
            AddCashbook(
                bankByBranch[hqBranch.Id], hqBranch.Id, prevMonthStart.AddDays(25).AddHours(8),
                $"DM-{tag}-RUTVON", CashbookEntryType.Payment, 20_000_000m,
                "MANUAL", "OWNER_DRAW", FinancialNature.OwnerDraw, CashbookTaxTreatment.NonDeductibleExpense,
                "Chủ hộ rút lợi nhuận phục vụ chi tiêu gia đình", $"RV-{tag}-01");

            // 3. Ghi nhận toàn bộ hóa đơn bán hàng POS (Orders) vào Sổ Quỹ Thu Chi
            var orders = await db.Orders.IgnoreQueryFilters()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && o.Status != "Cancelled")
                .OrderBy(o => o.CreatedAt)
                .ToListAsync(ct);
            foreach (var order in orders)
            {
                var isBank = string.Equals(order.PaymentMethod, "BANK_TRANSFER", StringComparison.OrdinalIgnoreCase);
                var targetAcc = isBank
                    ? bankByBranch.GetValueOrDefault(order.BranchId, bankByBranch[hqBranch.Id])
                    : tillByBranch.GetValueOrDefault(order.BranchId, tillByBranch[hqBranch.Id]);
                AddCashbook(
                    targetAcc, order.BranchId, order.CreatedAt,
                    "CB-" + order.OrderCode, CashbookEntryType.Receipt, order.FinalAmount,
                    "POS", "POS", FinancialNature.OtherIncome, CashbookTaxTreatment.TaxableRevenue,
                    $"Thu tiền hóa đơn bán lẻ POS #{order.OrderCode} ({(isBank ? "Chuyển khoản VietQR" : "Tiền mặt")})",
                    order.OrderCode, order.Id);
            }

            // 4. Chấm công thực tế (EmployeeSchedules) & Bảng tính lương (Payslips) kỳ Tháng trước + Tháng hiện tại
            var employees = await db.Employees.IgnoreQueryFilters()
                .Include(e => e.Allowances)
                .Where(e => e.TenantId == tenantId && !e.IsDeleted && e.Status == EmployeeStatus.Active)
                .OrderBy(e => e.EmployeeCode)
                .ToListAsync(ct);
            var shiftsByBranch = (await db.ShiftConfigs.IgnoreQueryFilters()
                .Where(s => s.TenantId == tenantId && !s.IsDeleted)
                .ToListAsync(ct))
                .GroupBy(s => s.BranchId)
                .ToDictionary(g => g.Key, g => g.First());

            var payrollPeriods = new[]
            {
                (MonthStart: prevMonthStart, IsCurrentMonth: false),
                (MonthStart: currentMonthStart, IsCurrentMonth: true)
            };

            foreach (var (pStart, isCurrent) in payrollPeriods)
            {
                var periodMonth = pStart.ToString("yyyy-MM");
                var periodShort = pStart.ToString("yyMM");
                var maxWorkDay = isCurrent ? Math.Max(1, Math.Min(today.Day - 1, 26)) : 26;
                var seq = 0;

                foreach (var (emp, empIndex) in employees.Select((e, i) => (e, i)))
                {
                    seq++;
                    var shift = shiftsByBranch.GetValueOrDefault(emp.BranchId);
                    var shiftCode = shift?.ShiftCode ?? "CA-NGAY";
                    var shiftName = shift?.ShiftName ?? "Ca ngày demo";
                    var plannedStart = shift?.StartTime ?? new TimeSpan(8, 0, 0);
                    var plannedEnd = shift?.EndTime ?? new TimeSpan(16, 0, 0);

                    var payslipId = Guid.NewGuid();
                    var workedDays = 0m;
                    var totalHours = 0m;
                    var otHours = 0m;
                    var lateMinutesTotal = 0;
                    var targetShifts = isCurrent
                        ? Math.Max(1, Math.Min(maxWorkDay, empIndex % 3 == 0 ? 25 : 24))
                        : (empIndex % 3 == 0 ? 26 : 25);

                    for (var d = 1; d <= targetShifts; d++)
                    {
                        var workDate = AsDbTime(pStart.AddDays(d - 1));
                        var isOtDay = d is 5 or 15;
                        var isLateDay = d == 10 && empIndex % 2 == 1;
                        var lateMins = isLateDay ? 5 : 0;
                        var otMins = isOtDay ? 120 : 0;
                        var actualHours = 8m + (otMins / 60m);

                        db.EmployeeSchedules.Add(new EmployeeSchedule
                        {
                            TenantId = tenantId,
                            EmployeeId = emp.Id,
                            BranchId = emp.BranchId,
                            ShiftConfigId = shift?.Id,
                            PayslipId = payslipId,
                            WorkDate = workDate,
                            ShiftCode = shiftCode,
                            ShiftName = shiftName,
                            PlannedStartTime = plannedStart,
                            PlannedEndTime = plannedEnd,
                            DurationHours = 8m,
                            CheckInTime = AsDbTime(pStart.AddDays(d - 1).Add(plannedStart).AddMinutes(lateMins)),
                            CheckOutTime = AsDbTime(pStart.AddDays(d - 1).Add(plannedEnd).AddMinutes(otMins)),
                            CheckInMethod = "FACE_ID",
                            CheckOutMethod = "FACE_ID",
                            FaceMatchScore = 98.6m,
                            LateMinutes = lateMins,
                            OvertimeMinutes = otMins,
                            ActualWorkHours = actualHours,
                            Status = ScheduleStatus.Completed
                        });

                        workedDays += 1m;
                        totalHours += actualHours;
                        otHours += otMins / 60m;
                        lateMinutesTotal += lateMins;
                    }

                    const decimal standardDays = 26m;
                    var baseSalaryEarned = Math.Round(emp.BaseRate * workedDays / standardDays, 0, MidpointRounding.AwayFromZero);
                    var hourlyRate = emp.BaseRate / (standardDays * 8m);
                    var overtimePay = Math.Round(hourlyRate * otHours * 1.5m, 0, MidpointRounding.AwayFromZero);
                    var allowances = emp.Allowances.Where(a => a.Amount > 0).ToList();
                    var totalAllowance = allowances.Sum(a => a.Amount);
                    var allowanceJson = allowances.Count > 0
                        ? JsonSerializer.Serialize(allowances.Select(a => new { name = a.Name, amount = a.Amount }))
                        : null;
                    var totalEarnings = baseSalaryEarned + overtimePay + totalAllowance;
                    var insuranceBase = emp.InsuranceBaseSalary ?? 5_000_000m;
                    var socialInsurance = Math.Round(insuranceBase * 0.105m, 0, MidpointRounding.AwayFromZero);
                    var netSalary = Math.Max(0m, totalEarnings - socialInsurance);

                    // Tháng trước: 100% Paid; Tháng hiện tại: 2/3 Paid, 1/3 Unpaid để tiện thao tác trả lương khi demo
                    var shouldPay = !isCurrent || (empIndex % 3 != 2);
                    var payslipCode = $"PL-{periodShort}-{tag}-{seq:D4}";
                    Guid? salaryCashbookId = null;
                    string? salaryVoucherCode = null;
                    DateTime? paidAt = null;

                    if (shouldPay)
                    {
                        var payDay = isCurrent ? Math.Max(1, today.Day - 1) : 28;
                        var payTime = pStart.AddDays(payDay - 1).AddHours(9).AddMinutes(seq);
                        paidAt = AsDbTime(payTime);
                        var bank = bankByBranch.GetValueOrDefault(emp.BranchId, bankByBranch[hqBranch.Id]);
                        salaryVoucherCode = $"PC-LUONG-{periodShort}-{tag}-{seq:D3}";
                        var salaryDesc = $"Chi trả lương kỳ {periodMonth} cho nhân viên {emp.FullName} ({payslipCode})";

                        var cbEntry = AddCashbook(
                            bank, emp.BranchId, payTime, salaryVoucherCode,
                            CashbookEntryType.Payment, netSalary, "SALARY", "SALARY",
                            FinancialNature.OperatingExpense, CashbookTaxTreatment.DeductibleExpense,
                            salaryDesc, payslipCode, payslipId);
                        salaryCashbookId = cbEntry.Id;

                        db.ExpenseVouchers.Add(new ExpenseVoucher
                        {
                            TenantId = tenantId, BranchId = emp.BranchId,
                            VoucherCode = $"EXP-SAL-{periodShort}-{tag}-{seq:D3}",
                            BeneficiaryName = emp.FullName, Category = "Salary", Amount = netSalary,
                            Status = ExpenseVoucherStatus.Paid, Nature = FinancialNature.OperatingExpense,
                            PaymentSourceType = FinanceAccountType.Bank, PaymentSourceAccountId = bank.Id,
                            IsTaxDeductible = true, IsSettled = true,
                            ExpenseDate = paidAt.Value, PaidAtUtc = paidAt.Value, ApprovedAtUtc = paidAt.Value,
                            CreatedAt = paidAt.Value, ReferenceCode = payslipCode, Note = salaryDesc
                        });
                    }

                    db.Payslips.Add(new Payslip
                    {
                        Id = payslipId,
                        TenantId = tenantId,
                        BranchId = emp.BranchId,
                        EmployeeId = emp.Id,
                        PayslipCode = payslipCode,
                        PeriodMonth = periodMonth,
                        SalaryType = SalaryType.Monthly,
                        BaseRate = emp.BaseRate,
                        InsuranceBaseSalary = insuranceBase,
                        StandardDays = standardDays,
                        StandardDayHours = 8m,
                        WorkedDays = workedDays,
                        TotalWorkHours = totalHours,
                        TotalShifts = (int)workedDays,
                        OtHours = otHours,
                        TotalLateMinutes = lateMinutesTotal,
                        BaseSalaryEarned = baseSalaryEarned,
                        OvertimePay = overtimePay,
                        TotalAllowance = totalAllowance,
                        AllowancesDetailJson = allowanceJson,
                        TotalEarnings = totalEarnings,
                        SocialInsurance = socialInsurance,
                        TotalDeductions = socialInsurance,
                        NetSalary = netSalary,
                        Status = shouldPay ? PayslipStatus.Paid : PayslipStatus.Unpaid,
                        PaidAt = paidAt,
                        PaymentMethod = shouldPay ? "BANK_TRANSFER" : null,
                        BankName = emp.BankName,
                        BankAccountNumber = emp.BankAccountNumber,
                        BankAccountHolder = emp.BankAccountHolder,
                        CashbookEntryId = salaryCashbookId,
                        CashbookVoucherCode = salaryVoucherCode,
                        ApprovedAt = AsDbTime(pStart.AddDays(Math.Max(1, maxWorkDay - 1)).AddHours(8)),
                        Note = shouldPay ? $"Đã tất toán lương kỳ {periodMonth}" : $"Bảng lương kỳ {periodMonth} chờ thanh toán",
                        CreatedAt = AsDbTime(pStart.AddDays(Math.Max(1, maxWorkDay - 1)))
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedDemoReceivingAsync(AppDbContext db, CancellationToken ct)
    {
        const string tenantId = "thviet-demo-pro";
        const string supplierCode = "DM-PRO-NHAP-B";
        // Both versions of the receiving demo use this supplier code as their completion marker.
        if (await db.Suppliers.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tenantId && s.Code == supplierCode, ct))
            return;

        var branches = await db.Branches.IgnoreQueryFilters()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.IsActive &&
                (b.BranchCode == "DEMO-pro-01" || b.BranchCode == "DEMO-pro-02"))
            .OrderBy(b => b.BranchCode).ToListAsync(ct);
        var receiverIds = new[] { "demo-pro-1-2", "demo-pro-2-2" };
        var ownerId = "demo-owner-pro";
        var userIds = receiverIds.Append(ownerId).ToArray();
        if (branches.Count != 2 || await db.Users.IgnoreQueryFilters()
            .CountAsync(u => userIds.Contains(u.Id) && !u.IsDeleted && u.IsActive, ct) != userIds.Length)
            return;

        var supplierA = await db.Suppliers.IgnoreQueryFilters().SingleOrDefaultAsync(
            s => s.TenantId == tenantId && s.Code == "DM-pro-NCC" && !s.IsDeleted, ct);
        var products = await db.Products.IgnoreQueryFilters().Include(p => p.Units)
            .Where(p => p.TenantId == tenantId && !p.IsDeleted &&
                (p.ProductCode == "DM-pro-SP-02" || p.ProductCode == "DM-pro-SP-03" || p.ProductCode == "DM-pro-SP-04"))
            .ToDictionaryAsync(p => p.ProductCode, ct);
        if (supplierA == null || products.Count != 3)
            return;

        var supplierB = new Supplier {
            TenantId = tenantId, Code = supplierCode, Name = "Thực phẩm Demo",
            Phone = "0902000002", Email = "ncc-b@demo.thviet.example"
        };
        db.Suppliers.Add(supplierB);
        var assignedBranches = await db.SupplierBranchAssignments.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.SupplierId == supplierA.Id)
            .Select(a => a.BranchId).ToListAsync(ct);
        foreach (var branch in branches.Where(b => !assignedBranches.Contains(b.Id)))
            db.SupplierBranchAssignments.Add(new SupplierBranchAssignment {
                TenantId = tenantId, BranchId = branch.Id, SupplierId = supplierA.Id
            });
        db.SupplierBranchAssignments.Add(new SupplierBranchAssignment {
            TenantId = tenantId, BranchId = branches[0].Id, SupplierId = supplierB.Id,
            DeliveryDaysJson = "[\"Mon\",\"Wed\",\"Fri\"]"
        });

        var milk = products["DM-pro-SP-02"];
        var water = products["DM-pro-SP-04"];
        var noodles = products["DM-pro-SP-03"];
        var carton = milk.Units.FirstOrDefault(u => u.UnitName == "Thùng" && !u.IsDeleted);
        if (carton == null)
        {
            carton = new ProductUnit(milk.Id, "Thùng", 12m, milk.SellingPrice * 12m, isPurchaseUnit: true) { TenantId = tenantId };
            db.ProductUnits.Add(carton);
        }
        var cartonCost = (milk.CostPrice ?? 25000m) * carton.ConversionRate;
        var existingLinks = await db.SupplierProducts.IgnoreQueryFilters()
            .Where(link => link.TenantId == tenantId && (link.ProductId == milk.Id ||
                (link.SupplierId == supplierA.Id && link.ProductId == water.Id))).ToListAsync(ct);
        foreach (var (supplier, product, unit, code, price) in new[] {
            (supplierA, milk, (ProductUnit?)carton, "SUA-12", cartonCost),
            (supplierB, milk, carton, "SUA-12", cartonCost * 1.04m),
            (supplierA, water, water.Units.FirstOrDefault(u => u.IsBaseUnit && !u.IsDeleted), "NUOC", water.CostPrice ?? 2500m),
            (supplierB, noodles, noodles.Units.FirstOrDefault(u => u.IsBaseUnit && !u.IsDeleted), "MI", noodles.CostPrice ?? 3000m) })
        {
            if (unit == null || existingLinks.Any(link => link.SupplierId == supplier.Id && link.ProductId == product.Id))
                continue;

            db.SupplierProducts.Add(new SupplierProduct {
                TenantId = tenantId, SupplierId = supplier.Id, ProductId = product.Id, SupplierProductCode = code,
                DeliveryUoM = unit.UnitName, DeliveryUomId = unit.Id, ConversionRate = unit.ConversionRate,
                AgreedWholesalePrice = price, IsPrimarySupplier = supplier == supplierA && !existingLinks.Any(
                    link => link.ProductId == product.Id && link.IsPrimarySupplier && !link.IsDeleted),
                MinimumOrderQuantity = product == milk ? 1 : 5,
                Status = product == water ? SupplierProductStatus.Inactive : SupplierProductStatus.Active
            });
        }

        var branchIds = branches.Select(b => b.Id).ToArray();
        var milkAllocations = await db.BranchProducts.IgnoreQueryFilters()
            .Where(bp => bp.TenantId == tenantId && bp.ProductId == milk.Id && branchIds.Contains(bp.BranchId) &&
                !bp.IsDeleted && bp.AllowedSupplierIdsJson == null).ToListAsync(ct);
        var allowedSuppliers = existingLinks.Where(link => link.ProductId == milk.Id && !link.IsDeleted)
            .Select(link => link.SupplierId).Append(supplierA.Id);
        foreach (var allocation in milkAllocations)
            allocation.SetAllowedSupplierIds(allowedSuppliers);

        var now = DateTime.UtcNow;
        var today = OrderMatrixRules.GetVietnamNow().Date;
        var draftDelivery = today.AddDays(Math.Max(1, supplierA.CutoffDayOffset + 1));
        if (draftDelivery.DayOfWeek == DayOfWeek.Sunday)
            draftDelivery = draftDelivery.AddDays(1);
        for (var i = 0; i < branches.Count; i++)
        {
            var branch = branches[i];

            foreach (var (status, offset) in new[] { ("DRAFT", 0), ("PENDING_APPROVAL", 1), ("APPROVED", 0), ("COMPLETED", -2) })
            {
                var isDraft = status == "DRAFT";
                var isCompleted = status == "COMPLETED";
                var isApproved = status == "APPROVED" || isCompleted;
                var baseCode = $"DM-PRO-NHAP-{i + 1}-{status}";
                var delivery = (isApproved ? today : draftDelivery).AddDays(offset);
                if (!isApproved && delivery.DayOfWeek == DayOfWeek.Sunday)
                    delivery = delivery.AddDays(1);
                var receiptTime = isCompleted ? now.AddDays(-2) : now;
                var quantity = isDraft ? 3m : 2m;
                var price = cartonCost;
                var po = new PurchaseOrder {
                    TenantId = tenantId, Code = baseCode, BranchId = branch.Id, SupplierId = supplierA.Id,
                    Status = status, DeliveryDate = isDraft ? null : delivery, TotalQty = quantity, TotalAmount = price * quantity,
                    CreatedByRole = isDraft ? "STAFF" : "STORE_OWNER", CreatedAt = isDraft ? now : receiptTime.AddHours(-2),
                    OrderedAtUtc = isDraft ? null : receiptTime.AddHours(-2),
                    SubmittedByUserId = isDraft ? null : receiverIds[i], SubmittedAtUtc = isDraft ? null : receiptTime.AddHours(-2),
                    ApprovedByUserId = isApproved ? ownerId : null, ApprovedAtUtc = isApproved ? receiptTime.AddHours(-1) : null,
                    SupplierCodeSnapshot = supplierA.Code, SupplierNameSnapshot = supplierA.Name, SupplierEmailSnapshot = supplierA.Email,
                    StoreCodeSnapshot = branch.BranchCode, StoreNameSnapshot = branch.Name, StoreAddressSnapshot = branch.Address
                };
                var detail = new PurchaseOrderDetail {
                    TenantId = tenantId, PurchaseOrderId = po.Id, ProductId = milk.Id, DeliveryDate = delivery,
                    EmployeeQty = 3m, StoreQty = isDraft ? null : quantity, IsOwnerAdjusted = !isDraft, FinalQty = quantity,
                    OrderedQty = isDraft ? null : quantity, ReceivedQty = isCompleted ? quantity : 0m,
                    IsClosed = isCompleted, UnitPrice = price, LineAmount = po.TotalAmount, DeliveryUoM = carton.UnitName,
                    ProductCodeSnapshot = milk.ProductCode, ProductNameSnapshot = milk.Name, PurchaseUnitNameSnapshot = carton.UnitName
                };
                po.Details.Add(detail);
                db.PurchaseOrders.Add(po);
                if (!isApproved)
                    continue;

                var receipt = new GoodsReceipt {
                    TenantId = tenantId, Code = baseCode + "-GRN", PurchaseOrderId = po.Id,
                    BranchId = branch.Id, SupplierId = supplierA.Id, ReceiverUserId = receiverIds[i],
                    Status = isCompleted ? "COMPLETED" : "DRAFT", ReceivedAtUtc = receiptTime, CreatedAt = receiptTime,
                    ConfirmedAtUtc = isCompleted ? receiptTime : null, ConfirmedByUserId = isCompleted ? receiverIds[i] : null,
                    SubTotal = po.TotalAmount, GrandTotal = po.TotalAmount, PaymentMethod = "CASH", CreateApOnConfirm = false
                };
                var line = new GoodsReceiptLine {
                    TenantId = tenantId, GoodsReceiptId = receipt.Id, ProductId = milk.Id, PurchaseOrderDetailId = detail.Id,
                    OrderedQty = quantity, DeliveredQty = quantity, AcceptedQty = quantity,
                    UnitPrice = price, LineAmount = po.TotalAmount, PurchaseUnitCost = price,
                    BatchCode = baseCode + "-LOT", ManufactureDate = receiptTime.Date.AddDays(-3),
                    ExpiryDate = receiptTime.Date.AddDays(isCompleted ? 30 : 45), CreatedAt = receiptTime
                };
                if (isCompleted)
                {
                    var stock = new BranchStock {
                        TenantId = tenantId, BranchId = branch.Id, SupplierId = supplierA.Id, ProductId = milk.Id,
                        BatchCode = line.BatchCode, ManufactureDate = line.ManufactureDate, ExpiryDate = line.ExpiryDate,
                        QuantityOnHand = quantity * carton.ConversionRate, LandedCostPerUnit = price / carton.ConversionRate,
                        CreatedAt = receiptTime
                    };
                    db.BranchStocks.Add(stock);
                    line.BranchStockId = stock.Id;
                }
                receipt.Lines.Add(line);
                db.GoodsReceipts.Add(receipt);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedPlansAsync(AppDbContext db, CancellationToken ct)
    {
        foreach (var (code, name, monthly, legacyMonthly, branches, staff) in new[] {
            ("TRIAL", "Gói Dùng Thử (Trải Nghiệm)", 0m, -1m, 1, 5),
            ("STANDARD", "Gói Thường (Cửa Hàng Độc Lập)", 100000m, 99000m, 1, 1),
            ("PRO", "Gói Pro (Chuỗi Cửa Hàng)", 250000m, 249000m, 2, 100) })
        {
            var existing = await db.SubscriptionPlans.IgnoreQueryFilters().FirstOrDefaultAsync(p => p.PlanCode == code, ct);
            if (existing != null)
            {
                if (legacyMonthly > 0m && existing.PriceMonthly == legacyMonthly)
                {
                    existing.PriceMonthly = monthly;
                    existing.PriceYearly = monthly * 12;
                }
                continue;
            }
            db.SubscriptionPlans.Add(new SubscriptionPlan {
                Id = "plan_" + code.ToLowerInvariant(), PlanCode = code, PlanName = name,
                PriceMonthly = monthly, PriceYearly = monthly * 12, MaxBranches = branches, MaxStaff = staff,
                EnabledModulesJson = code == "STANDARD"
                    ? "[\"Catalog\",\"Pos\",\"Inventory\",\"Supplier\",\"Finance\"]"
                    : "[\"Catalog\",\"Pos\",\"Inventory\",\"Supplier\",\"Finance\",\"HR\",\"Tax\",\"MultiBranch\"]"
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedAdminAsync(AppDbContext db, CancellationToken ct)
    {
        // Reuse the existing administrator instead of creating a second demo administrator.
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.IsAdmin && !u.IsDeleted, ct)) return;
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.UserName == "admin" || u.Id == "usr_super_admin", ct))
            throw new InvalidOperationException("Không thể tạo demo Admin do tên hoặc ID đã được sử dụng.");
        db.Users.Add(CreateUser("usr_super_admin", "admin", "Quản trị THViet Demo", "0901000000", "Admin@123456", true));
        await db.SaveChangesAsync(ct);
    }

    private static User CreateUser(string id, string username, string name, string phone, string password, bool admin = false)
    {
        var email = username + (admin || id.StartsWith("demo-owner-", StringComparison.Ordinal) ? "@mtgrms.vn" : "@demo.thviet.example");
        return new User {
            Id = id, UserName = username, FullName = name, Phone = phone, NormalizedPhone = phone,
            Email = email, NormalizedEmail = email.ToLowerInvariant(), PasswordHash = PasswordHasher.Hash(password),
            IsActive = true, IsAdmin = admin, IsEmailVerified = true, IsTwoFactorEnabled = false
        };
    }

    private static async Task SeedScenarioAsync(AppDbContext db, Scenario scenario, int number, string id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var paid = scenario.Plan is "STANDARD" or "PRO";
        var owner = CreateUser("demo-owner-" + scenario.Key, "demo." + scenario.Key,
            "Chủ cửa hàng " + scenario.Name, $"091000000{number}", "Demo@123456");
        owner.TrialConsumedAt = scenario.State == "NO_PLAN" ? null : now.AddDays(-5);
        if (scenario.State == "TRIAL") owner.TrialConsumedAt = now;
        db.Users.Add(owner);
        var tenant = new Tenant {
            Id = id, Code = "DEMO-" + scenario.Key.ToUpperInvariant(), Subdomain = "demo-" + scenario.Key,
            Name = scenario.Name, TaxCode = $"010889000{number}",
            City = "Hà Nội", Address = "Số 10 phố Demo, Quận Cầu Giấy, Hà Nội", Hotline = owner.Phone,
            CurrentPlan = scenario.Plan, SubscriptionStatus = scenario.State,
            Status = scenario.Key == "locked" ? "LOCKED" : scenario.Key == "grace" ? "GRACE_PERIOD" : "ACTIVE",
            SubscriptionExpiresAt = scenario.Plan == null ? null : now.AddDays(scenario.DaysLeft),
            FirstPaidAt = paid ? now.AddDays(scenario.DaysLeft - (scenario.Key == "pro-extra" ? 365 : scenario.Key == "pro" ? 90 : 30)) : null,
            TrialStartedAt = scenario.State == "TRIAL" ? now : null,
            TrialExpiresAt = scenario.State == "TRIAL" ? now.AddDays(3) : null,
            HasStaffManagementAddon = scenario.Plan == "STANDARD",
            ExtraBranches = scenario.Key == "pro-extra" ? 1 : 0,
            GracePeriodExpiresAt = scenario.Key is "grace" or "locked" ? now.AddDays(scenario.DaysLeft + 7) : null,
            LockType = scenario.Key == "locked" ? "SOFT" : null,
            LockReason = scenario.Key == "locked" ? "Dữ liệu demo: quá thời gian gia hạn" : null,
            LockedAt = scenario.Key == "locked" ? now.AddDays(-3) : null
        };
        db.Tenants.Add(tenant);
        db.TenantUsers.Add(new TenantUser { TenantId = id, UserId = owner.Id, Role = "STORE_OWNER" });
        var branches = Enumerable.Range(1, scenario.Branches).Select(i => new Branch {
            TenantId = id, BranchCode = $"DEMO-{scenario.Key}-{i:00}", Name = scenario.Name + $" - Chi nhánh {i}",
            Address = $"Số {i * 10} phố Demo, Hà Nội", Phone = $"0243888{number:00}{i:00}", IsHeadquarter = i == 1, IsActive = true
        }).ToList();
        db.Branches.AddRange(branches);
        if (paid) await SeedPurchasesAsync(db, tenant, scenario, ct);
        if (scenario.State != "NO_PLAN")
        {
            foreach (var (branch, b) in branches.Select((branch, i) => (branch, i + 1)))
            {
                var shift = new ShiftConfig { TenantId = id, BranchId = branch.Id, ShiftCode = $"DM-{scenario.Key}-{b}",
                    ShiftName = "Ca ngày demo", StartTime = new TimeSpan(8, 0, 0), EndTime = new TimeSpan(16, 0, 0), DurationHours = 8 };
                db.ShiftConfigs.Add(shift);
                for (var employeeIndex = 1; employeeIndex <= 3; employeeIndex++)
                {
                    var isManager = employeeIndex == 1;
                    var roleLabel = isManager ? "Quản lý CN" : "Nhân viên";
                    var staff = CreateUser($"demo-{scenario.Key}-{b}-{employeeIndex}", $"demo.{scenario.Key}.{b}.{employeeIndex}",
                        $"{roleLabel} {b}-{employeeIndex}", $"092{number:00}{b:00}{employeeIndex:000}", "Demo@123456");
                    db.Users.Add(staff);
                    db.TenantUsers.Add(new TenantUser { TenantId = id, UserId = staff.Id, Role = isManager ? "BRANCH_MANAGER" : "STAFF" });
                    var employee = new Employee {
                        TenantId = id, BranchId = branch.Id, UserId = staff.Id,
                        EmployeeCode = $"DM-{scenario.Key}-{b}-{employeeIndex}", FullName = staff.FullName, Phone = staff.Phone!, Email = staff.Email,
                        CitizenId = $"099{number:00}{b:00}{employeeIndex:00000}", StartDate = now.AddMonths(-8),
                        BaseRate = isManager ? 9_000_000m : 6_500_000m,
                        HasLaborContract = true,
                        InsuranceBaseSalary = isManager ? 6_000_000m : 5_000_000m,
                        BankName = "Vietcombank",
                        BankAccountNumber = $"102868{number:00}{b:00}{employeeIndex:00}",
                        BankAccountHolder = $"NHAN VIEN DEMO {b} {employeeIndex}",
                        Status = EmployeeStatus.Active
                    };
                    employee.Allowances.Add(new EmployeeAllowance { TenantId = id, EmployeeId = employee.Id, Name = "Phụ cấp ăn trưa", Amount = 780_000m });
                    if (isManager)
                    {
                        employee.Allowances.Add(new EmployeeAllowance { TenantId = id, EmployeeId = employee.Id, Name = "Phụ cấp trách nhiệm quản lý", Amount = 1_200_000m });
                    }
                    db.Employees.Add(employee);
                    db.EmployeeSchedules.Add(new EmployeeSchedule { TenantId = id, EmployeeId = employee.Id,
                        BranchId = branch.Id, ShiftConfigId = shift.Id, WorkDate = now.AddHours(7).Date,
                        ShiftCode = shift.ShiftCode, ShiftName = shift.ShiftName, PlannedStartTime = shift.StartTime,
                        PlannedEndTime = shift.EndTime, DurationHours = 8 });
                }
            }
            await SeedOperationsAsync(db, id, branches, now, ct);
        }
    }

    private static async Task SeedPurchasesAsync(AppDbContext db, Tenant tenant, Scenario scenario, CancellationToken ct)
    {
        var plan = await db.SubscriptionPlans.SingleAsync(p => p.PlanCode == scenario.Plan, ct);
        var months = scenario.Key == "pro-extra" ? 12 : scenario.Key == "pro" ? 3 : 1;
        var basePrice = months == 12 ? plan.PriceYearly : plan.PriceMonthly * months;
        var addon = scenario.Plan == "STANDARD" ? 30000m * months : scenario.Key == "pro-extra" ? 80000m * months : 0;
        var vat = Math.Round(basePrice * 0.1m, 2);
        var total = basePrice + vat + addon;
        var purchaseAt = tenant.FirstPaidAt!.Value;
        db.WalletTransactions.Add(new WalletTransaction { TenantId = tenant.Id, TransactionCode = "DEMO-" + scenario.Key + "-TOPUP",
            Type = "TOPUP", Amount = total, BalanceBefore = 0, BalanceAfter = total, PaymentMethod = "BANK_TRANSFER",
            Status = "SUCCESS", Description = "Nạp ví demo để mua gói", CreatedAt = purchaseAt.AddMinutes(-1), CompletedAt = purchaseAt.AddMinutes(-1) });
        db.WalletTransactions.Add(new WalletTransaction { TenantId = tenant.Id, TransactionCode = "DEMO-" + scenario.Key + "-PLAN",
            Type = "PURCHASE_PLAN", Amount = basePrice + vat, BalanceBefore = total, BalanceAfter = addon, PaymentMethod = "WALLET",
            Status = "SUCCESS", Description = $"Demo mua {scenario.Plan} ({months} tháng)", CreatedAt = purchaseAt, CompletedAt = purchaseAt });
        if (addon > 0)
            db.WalletTransactions.Add(new WalletTransaction { TenantId = tenant.Id, TransactionCode = "DEMO-" + scenario.Key + "-ADDON",
                Type = "PURCHASE_ADDON", Amount = addon, BalanceBefore = addon, BalanceAfter = 0, PaymentMethod = "WALLET",
                Status = "SUCCESS", Description = scenario.Plan == "STANDARD" ? "Demo mua quản lý nhân viên" : "Demo mua thêm 1 chi nhánh",
                CreatedAt = purchaseAt.AddSeconds(1), CompletedAt = purchaseAt.AddSeconds(1) });
    }

    private static async Task SeedOperationsAsync(AppDbContext db, string tenantId, List<Branch> branches, DateTime now, CancellationToken ct)
    {
        var tag = tenantId["thviet-demo-".Length..];
        var category = new Category { TenantId = tenantId, CategoryCode = "DM-" + tag, Name = "Hàng tạp hóa demo" };
        db.Categories.Add(category);
        var products = new List<Product>();
        foreach (var (name, unit, cost, price, stock) in new[] {
            ("Gạo thơm 5 kg", "Túi", 95000m, 120000m, 50m),
            ("Sữa tươi 1 lít", "Hộp", 25000m, 32000m, 8m),
            ("Mì ăn liền", "Gói", 3000m, 5000m, 0m),
            ("Nước suối 500 ml", "Chai", 2500m, 5000m, 100m),
            ("Dầu ăn 1 lít", "Chai", 36000m, 45000m, 4m) })
        {
            var product = new Product { TenantId = tenantId, CategoryId = category.Id, ProductCode = $"DM-{tag}-SP-{products.Count + 1:00}",
                Name = name, BaseUnit = unit, CostPrice = cost, SellingPrice = price, MinStock = 10, HasBatches = true };
            product.Units.Add(new ProductUnit { TenantId = tenantId, ProductId = product.Id, UnitName = unit,
                ConversionRate = 1, Price = price, IsBaseUnit = true, IsPurchaseUnit = true });
            products.Add(product);
            db.Products.Add(product);
            foreach (var branch in branches)
            {
                db.BranchProducts.Add(new BranchProduct { TenantId = tenantId, BranchId = branch.Id, ProductId = product.Id });
                db.BranchStocks.Add(new BranchStock { TenantId = tenantId, BranchId = branch.Id, ProductId = product.Id,
                    BatchCode = "DEMO-" + product.ProductCode, QuantityOnHand = stock, LandedCostPerUnit = cost,
                    ManufactureDate = now.AddDays(-15), ExpiryDate = now.AddDays(name.StartsWith("Sữa") ? 5 : 180) });
            }
        }
        var supplier = new Supplier { TenantId = tenantId, Code = "DM-" + tag + "-NCC", Name = "Nhà phân phối Demo Việt", Phone = "0902000000" };
        if (tag == "pro")
            supplier.Email = "ncc-a@demo.thviet.example";
        db.Suppliers.Add(supplier);
        foreach (var (branch, index) in branches.Select((b, i) => (b, i + 1)))
        {
            db.FinanceAccounts.Add(new FinanceAccount { TenantId = tenantId, BranchId = branch.Id, AccountType = FinanceAccountType.Till, AccountName = "Quỹ tiền mặt demo" });
            var standalonePoStatuses = tag == "pro" ? Array.Empty<string>() : new[] { "PENDING_APPROVAL", "APPROVED" };
            foreach (var status in standalonePoStatuses)
            {
                var po = new PurchaseOrder { TenantId = tenantId, BranchId = branch.Id, SupplierId = supplier.Id,
                    Code = $"DM-{tag}-PO-{index}-{status}", Status = status, OrderedAtUtc = now, DeliveryDate = now.AddDays(1), TotalQty = 20, TotalAmount = 500000 };
                po.Details.Add(new PurchaseOrderDetail { TenantId = tenantId, ProductId = products[1].Id,
                    FinalQty = 20, OrderedQty = 20, UnitPrice = 25000, LineAmount = 500000, DeliveryUoM = "Hộp" });
                db.PurchaseOrders.Add(po);
            }
            for (var day = 0; day < 7; day++)
            {
                // Today's invoices are in the past, including when seeded early in the morning.
                var soldAt = now.AddDays(-day).AddMinutes(-(10 + (day * 25) + (index * 15)));
                var paymentMethod = day % 2 == 0 ? "BANK_TRANSFER" : "CASH";
                var lineSpecs = new (Product Prod, decimal Qty)[]
                {
                    (products[0], 45m + day * 5m + index * 4m),   // Gạo thơm 5kg (120k)
                    (products[4], 60m + day * 6m + index * 5m),   // Dầu ăn 1L (45k)
                    (products[1], 36m + day * 4m + index * 2m),   // Sữa tươi 1L (32k)
                    (products[3], 140m + day * 15m + index * 10m) // Nước suối 500ml (5k)
                };
                var orderTotal = lineSpecs.Sum(x => x.Prod.SellingPrice * x.Qty);
                var order = new Order
                {
                    TenantId = tenantId, BranchId = branch.Id, OrderCode = $"DM-{tag}-HD-{index}-{day}",
                    OrderDate = soldAt, CreatedAt = soldAt, BusinessDate = DateOnly.FromDateTime(soldAt.AddHours(7)),
                    TotalAmount = orderTotal, FinalAmount = orderTotal,
                    Status = "Completed", PaymentStatus = "PAID", PaymentMethod = paymentMethod,
                    CashierName = $"Nhân viên {index}-2"
                };
                foreach (var (prod, qty) in lineSpecs)
                {
                    order.Details.Add(new OrderDetail
                    {
                        ProductId = prod.Id, Qty = qty, UnitPrice = prod.SellingPrice,
                        ActualPrice = prod.SellingPrice, CostPriceAtSale = prod.CostPrice!.Value, UnitName = prod.BaseUnit,
                        ProductUnitId = prod.Units.Single().Id, CreatedAt = soldAt
                    });
                }
                db.Orders.Add(order);
            }
            db.ExpenseVouchers.Add(new ExpenseVoucher {
                TenantId = tenantId, BranchId = branch.Id,
                VoucherCode = $"DM-{tag}-CP-{index}", BeneficiaryName = "Dịch vụ Kỹ thuật Điện lạnh Hà Nội",
                Category = "Bảo trì thiết bị", Amount = 1_500_000m,
                Status = ExpenseVoucherStatus.PendingApproval, Nature = FinancialNature.OperatingExpense,
                IsTaxDeductible = true, DueDate = DateOnly.FromDateTime(now.AddHours(7).AddDays(2)),
                ExpenseDate = now, CreatedAt = now,
                Note = $"Bảo dưỡng định kỳ tủ mát trưng bày chi nhánh {index}"
            });
        }
        await db.SaveChangesAsync(ct);
    }

}
