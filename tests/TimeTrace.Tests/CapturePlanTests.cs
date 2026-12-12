using System.IO;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CapturePlanTests
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UsesLocalWeekdayAndAnExclusiveEnd()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var plan = new CapturePlan(true, 1 << (int)DayOfWeek.Monday, new(9, 0), new(18, 0));
        Assert.False(plan.Allows(Monday.AddMinutes(59), zone));
        Assert.True(plan.Allows(Monday.AddHours(1), zone));
        Assert.True(plan.Allows(Monday.AddHours(10).AddTicks(-1), zone));
        Assert.False(plan.Allows(Monday.AddHours(10), zone));
        Assert.False(plan.Allows(Monday.AddDays(1).AddHours(1), zone));
    }

    [Fact]
    public void OvernightCaptureBelongsToTheDayItStarted()
    {
        var plan = new CapturePlan(true, 1 << (int)DayOfWeek.Sunday, new(22, 0), new(2, 0));
        Assert.True(plan.Allows(Monday.AddHours(-2), TimeZoneInfo.Utc));
        Assert.True(plan.Allows(Monday, TimeZoneInfo.Utc));
        Assert.False(plan.Allows(Monday.AddHours(2), TimeZoneInfo.Utc));
        Assert.False(plan.Allows(Monday.AddHours(22), TimeZoneInfo.Utc));
        Assert.True((plan with { Enabled = false }).Allows(Monday.AddHours(22), TimeZoneInfo.Utc));
    }

    [Fact]
    public void LegacyRecordingPreferencesRemainUnrestrictedAndNewPlansPersist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timetrace-plan-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"RestoreState":true,"LastState":1,"SamplingSeconds":120,"IdleSeconds":300}""");
            var settings = new RecordingPreferencesFile(path);
            var legacy = settings.Read();
            Assert.Null(legacy.CapturePlan);
            var plan = CapturePlan.Default with { Enabled = true };
            settings.Save(legacy with { CapturePlan = plan });
            Assert.Equal(plan, new RecordingPreferencesFile(path).Read().CapturePlan);
        }
        finally { File.Delete(path); }
    }
}
