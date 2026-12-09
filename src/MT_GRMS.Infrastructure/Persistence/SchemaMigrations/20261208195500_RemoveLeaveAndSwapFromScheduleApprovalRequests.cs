using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class RemoveLeaveAndSwapFromScheduleApprovalRequests : Migration
{
    public const string MigrationId = "20261208195500_RemoveLeaveAndSwapFromScheduleApprovalRequests";

    public const string UpSql = """
        -- Gỡ bỏ chức năng nhân viên xin nghỉ ca (LeaveRequest) và đổi ca (ShiftSwap) trên bảng ScheduleApprovalRequests
        DO $$
        BEGIN
            IF EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'ScheduleApprovalRequests'
            ) THEN
                DELETE FROM public."ScheduleApprovalRequests"
                WHERE "RequestType" IN ('LeaveRequest', 'ShiftSwap');

                ALTER TABLE public."ScheduleApprovalRequests"
                    DROP COLUMN IF EXISTS "LeaveType",
                    DROP COLUMN IF EXISTS "IsPaidLeave";
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Không khôi phục cột đã gỡ bỏ.
    }
}
