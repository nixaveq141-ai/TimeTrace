namespace TimeTrace.Core;

public sealed record ReportSchedule(bool Enabled, ReportPeriod Period, TimeOnly Time, DateTimeOffset EnabledSince,
    ReportTemplate Template, CustomReportTemplate? CustomTemplate, bool UseAi, string? LastRunId = null)
{
    public ScheduledReport? GetDue(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!Enabled) return null;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var boundary = Period switch
        {
            ReportPeriod.Day => date,
            ReportPeriod.Week => date.AddDays(-((int)date.DayOfWeek + 6) % 7),
            ReportPeriod.Month => new DateOnly(date.Year, date.Month, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(Period))
        };
        var due = AtTime(boundary, zone);
        if (due > now)
        {
            boundary = Period switch
            {
                ReportPeriod.Day => boundary.AddDays(-1),
                ReportPeriod.Week => boundary.AddDays(-7),
                _ => boundary.AddMonths(-1)
            };
            due = AtTime(boundary, zone);
        }
        var prefix = $"scheduled-{Period}-";
        var id = FormattableString.Invariant($"{prefix}{boundary:yyyyMMdd}");
        var alreadyCovered = LastRunId is { } last && last.Length == prefix.Length + 8 &&
            last.StartsWith(prefix, StringComparison.Ordinal) && string.CompareOrdinal(id, last) <= 0;
        return due < EnabledSince || alreadyCovered ? null
            : new ScheduledReport(id, ReportRange.ForDate(Period, boundary.AddDays(-1), zone));
    }

    private DateTimeOffset AtTime(DateOnly date, TimeZoneInfo zone)
    {
        var clock = date.ToDateTime(Time);
        while (zone.IsInvalidTime(clock)) clock = clock.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(clock) ? zone.GetAmbiguousTimeOffsets(clock).Max() : zone.GetUtcOffset(clock);
        return new DateTimeOffset(clock, offset);
    }
}

public sealed record ScheduledReport(string Id, ReportRange Range);
