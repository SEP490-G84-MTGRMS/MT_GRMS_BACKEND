namespace MT_GRMS.Domain.Enums;

/// <summary>
/// Phân loại khoản điều chỉnh phát sinh trên ca làm việc (EmployeeSchedule): Thưởng hoặc Phạt vi phạm.
/// </summary>
public enum ScheduleAdjustmentType
{
    Bonus = 1,   // Thưởng (cộng vào thu nhập kỳ lương)
    Penalty = 2  // Phạt vi phạm / khấu trừ (trừ khỏi thu nhập kỳ lương)
}
