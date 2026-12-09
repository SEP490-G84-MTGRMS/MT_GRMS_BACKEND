using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class ConvertShiftZReportDateTimesToVnTimestamp : Migration
{
    public const string MigrationId = "20261208131000_ConvertShiftZReportDateTimesToVnTimestamp";

    public const string UpSql = """
        -- Chuẩn hóa các cột DateTime của ShiftZReports sang timestamp without time zone (giờ Việt Nam UTC+7)
        DO $$
        DECLARE
            col_name text;
            col_type text;
        BEGIN
            IF EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'ShiftZReports'
            ) THEN
                FOREACH col_name IN ARRAY ARRAY['OpenedAtUtc', 'ClosedAtUtc', 'CreatedAt', 'UpdatedAt']
                LOOP
                    SELECT data_type INTO col_type
                    FROM information_schema.columns
                    WHERE table_schema = 'public'
                      AND table_name = 'ShiftZReports'
                      AND column_name = col_name;

                    IF col_type = 'timestamp with time zone' THEN
                        EXECUTE format(
                            'ALTER TABLE public."ShiftZReports" ALTER COLUMN %I TYPE timestamp without time zone USING (%I AT TIME ZONE ''Asia/Ho_Chi_Minh'')',
                            col_name, col_name
                        );
                    END IF;
                END LOOP;
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Migration chuẩn hóa kiểu dữ liệu DateTime về UTC+7, không rollback phá hủy dữ liệu.
    }
}
