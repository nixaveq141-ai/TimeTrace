namespace TimeTrace.Core;

public sealed record CapturePlan(bool Enabled, int Days, TimeOnly Start, TimeOnly End)
{
    public static CapturePlan Default { get; } = new(false, 0b0111110, new TimeOnly(9, 0), new TimeOnly(18, 0));

    public bool IsValid => Days is >= 0 and <= 127 && Start != End && (!Enabled || Days != 0);

    public bool IncludesDay(DayOfWeek day) => (Days & (1 << (int)day)) != 0;

    public bool Allows(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!Enabled) return true;
        if (!IsValid) return false;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var clock = TimeOnly.FromDateTime(local.DateTime);
        if (Start < End) return IncludesDay(local.DayOfWeek) && clock >= Start && clock < End;

        if (clock >= Start) return IncludesDay(local.DayOfWeek);
        var previousDay = (DayOfWeek)(((int)local.DayOfWeek + 6) % 7);
        return clock < End && IncludesDay(previousDay);
    }
}
