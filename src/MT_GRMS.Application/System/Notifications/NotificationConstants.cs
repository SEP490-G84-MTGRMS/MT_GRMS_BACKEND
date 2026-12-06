namespace MT_GRMS.Application.Notifications;

public static class NotificationTypes
{
    public const string RequestSubmitted = "REQUEST_SUBMITTED";
    public const string RequestReviewed = "REQUEST_REVIEWED";
    public const string SchedulePublished = "SCHEDULE_PUBLISHED";
    public const string ScheduleSwapped = "SCHEDULE_SWAPPED";
    public const string PayslipGenerated = "PAYSLIP_GENERATED";
    public const string PayslipPaid = "PAYSLIP_PAID";
}

public static class NotificationRoutes
{
    public const string OwnerApprovalRequests = "/store-owner/employees/approval-requests";
    public const string EmployeeAttendance = "/employee/attendance";
    public const string EmployeePayroll = "/employee/payroll";
}
