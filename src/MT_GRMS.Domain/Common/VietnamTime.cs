namespace MT_GRMS.Domain.Common;

public static class VietnamTime
{
    public static DateTime Now =>
        DateTime.SpecifyKind(DateTime.UtcNow.AddHours(7), DateTimeKind.Unspecified);

    public static DateTime Normalize(DateTime value)
    {
        DateTime vn = value;
        if (value.Kind == DateTimeKind.Utc)
        {
            vn = value.AddHours(7);
        }
        else if (value.Kind == DateTimeKind.Local)
        {
            vn = value.ToUniversalTime().AddHours(7);
        }

        return DateTime.SpecifyKind(vn, DateTimeKind.Unspecified);
    }

    public static DateTime? Normalize(DateTime? value)
    {
        return value.HasValue ? Normalize(value.Value) : null;
    }
}
