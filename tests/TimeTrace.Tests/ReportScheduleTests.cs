using TimeTrace.Core;
using TimeTrace.Storage;
using System.IO;
using System.Text.Json;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ReportScheduleTests
{
    private static readonly DateTimeOffset Enabled = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LegacyPlanAndMultipleFrequenciesKeepIndependentRunMarkers()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timetrace-schedule-{Guid.NewGuid():N}.json");
        try
        {
            var now = new DateTimeOffset(2027, 2, 1, 10, 0, 0, TimeSpan.Zero);
            var daily = Schedule(ReportPeriod.Day);
            daily = daily with { LastRunId = daily.GetDue(now, TimeZoneInfo.Utc)!.Id };
            File.WriteAllText(path, JsonSerializer.Serialize(daily));
            var file = new ReportScheduleFile(path);
            Assert.Equal(daily, Assert.Single(file.Read()));
            file.Save([daily, Schedule(ReportPeriod.Week), Schedule(ReportPeriod.Month)]);
            var plans = file.Read();
            Assert.Equal(3, plans.Count);
            Assert.Null(plans[0].GetDue(now, TimeZoneInfo.Utc));
            Assert.Equal(2, plans.Skip(1).Select(plan => plan.GetDue(now, TimeZoneInfo.Utc)!.Id).Distinct().Count());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(ReportPeriod.Day, 2026, 12, 7, 2026, 12, 6)]
    [InlineData(ReportPeriod.Week, 2026, 12, 7, 2026, 11, 30)]
    [InlineData(ReportPeriod.Month, 2027, 1, 1, 2026, 12, 1)]
    public void DueTimeUsesThePreviousCompletePeriod(ReportPeriod period, int year, int month, int day,
        int startYear, int startMonth, int startDay)
    {
        var boundary = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero);
        var schedule = Schedule(period);
        var due = schedule.GetDue(boundary.AddHours(9), TimeZoneInfo.Utc)!;

        Assert.Equal(new DateTimeOffset(startYear, startMonth, startDay, 0, 0, 0, TimeSpan.Zero), due.Range.Start);
        Assert.Equal(boundary, due.Range.End);
        Assert.NotEqual(due.Id, schedule.GetDue(boundary.AddHours(8), TimeZoneInfo.Utc)!.Id);
        Assert.Null((schedule with { LastRunId = due.Id }).GetDue(boundary.AddHours(8), TimeZoneInfo.Utc));
        Assert.Null((schedule with { LastRunId = due.Id }).GetDue(boundary.AddHours(12), TimeZoneInfo.Utc));
        Assert.Null((schedule with { EnabledSince = boundary.AddHours(10) }).GetDue(boundary.AddHours(10), TimeZoneInfo.Utc));
    }

    [Fact]
    public void MissedRunsCatchUpOnlyTheMostRecentPeriod()
    {
        var now = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var schedule = Schedule(ReportPeriod.Week);
        var due = schedule.GetDue(now, TimeZoneInfo.Utc);

        Assert.NotNull(due);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), due.Range.End);
        Assert.Null((schedule with { Enabled = false }).GetDue(now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void SkippedClockTimeRunsAtTheFirstValidLocalTime()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var schedule = Schedule(ReportPeriod.Day) with
        {
            Time = new TimeOnly(2, 30),
            EnabledSince = new DateTimeOffset(2026, 3, 7, 17, 0, 0, TimeSpan.Zero)
        };
        var transition = new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero);

        Assert.Null(schedule.GetDue(transition.AddMinutes(-1), zone));
        Assert.Equal("scheduled-Day-20260308", schedule.GetDue(transition, zone)?.Id);
    }

    private static ReportSchedule Schedule(ReportPeriod period) =>
        new(true, period, new TimeOnly(9, 0), Enabled, ReportTemplate.Work, null, false);
}
