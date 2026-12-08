using System.Text.Json;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class SamplingScheduleTests
{
    [Fact]
    public void SamplesAtConfiguredIntervalWithoutBackfillingDelayedTicks()
    {
        var schedule = new SamplingSchedule();
        var interval = SamplingSchedule.DefaultIntervalSeconds;
        Assert.Equal(120, interval);
        Assert.True(schedule.TryTakeSample(1000, interval, eligible: true, busy: false));
        Assert.False(schedule.TryTakeSample(120999, interval, eligible: true, busy: false));
        Assert.True(schedule.TryTakeSample(121000, interval, eligible: true, busy: false));
        Assert.True(schedule.TryTakeSample(720000, interval, eligible: true, busy: false));
        Assert.False(schedule.TryTakeSample(720001, interval, eligible: true, busy: false));
    }

    [Fact]
    public void RecoveryResamplesOnceAndMissedBusyTicksAreDropped()
    {
        var schedule = new SamplingSchedule();
        Assert.True(schedule.TryTakeSample(0, 10, eligible: true, busy: false));
        Assert.False(schedule.TryTakeSample(10000, 10, eligible: true, busy: true));
        Assert.False(schedule.TryTakeSample(11000, 10, eligible: true, busy: false));
        Assert.False(schedule.TryTakeSample(50000, 10, eligible: false, busy: false));
        Assert.False(schedule.TryTakeSample(65000, 10, eligible: false, busy: false));
        Assert.True(schedule.TryTakeSample(70000, 10, eligible: true, busy: false));
        Assert.False(schedule.TryTakeSample(70001, 10, eligible: true, busy: false));
    }

    [Fact]
    public void TheIdleThresholdAndUnknownInputBothBlockSampling()
    {
        Assert.True(SamplingSchedule.InputRecentlyActive(TimeSpan.FromSeconds(299.9), 300));
        Assert.False(SamplingSchedule.InputRecentlyActive(TimeSpan.FromSeconds(300), 300));
        Assert.False(SamplingSchedule.InputRecentlyActive(null, 300));
        Assert.True(SamplingSchedule.InputRecentlyActive(TimeSpan.Zero, 300));
    }

    [Fact]
    public void OldPreferencesUseSafeDefaultsAndNewOptionsSurviveReopen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TimeTrace-sampling-{Guid.NewGuid():N}.json");
        var file = new RecordingPreferencesFile(path);
        try
        {
            File.WriteAllText(path, """{"RestoreState":true,"LastState":2}""");
            var legacy = file.Read();
            Assert.Equal(RecordingState.Paused, legacy.InitialState);
            Assert.Equal(120, legacy.SamplingSeconds);
            Assert.Equal(300, legacy.IdleSeconds);
            Assert.Null(legacy.DisplayIds);
            Assert.Null(legacy.CloudConsent);

            var profile = new ModelProfile(ModelProvider.Cloud, "https://example.com/v1", "vision",
                CredentialId: Guid.NewGuid(), TestPassed: true);
            Assert.False((legacy with { CloudConsent = profile }).AllowsAutomaticCapture(profile));
            file.Save(legacy with { SamplingSeconds = 45, IdleSeconds = 180, DisplayIds = ["selected"], CloudConsent = profile, CloudContextConfirmed = true });
            var reopened = new RecordingPreferencesFile(path).Read();
            Assert.Equal(45, reopened.SamplingSeconds);
            Assert.Equal(180, reopened.IdleSeconds);
            Assert.Equal("selected", Assert.Single(Assert.IsType<string[]>(reopened.DisplayIds)));
            Assert.True(reopened.AllowsAutomaticCapture(profile));
            Assert.False(reopened.AllowsAutomaticCapture(profile with { Endpoint = "https://other.example/v1" }));
            Assert.False(reopened.AllowsAutomaticCapture(profile with { Model = "other" }));
            Assert.False(reopened.AllowsAutomaticCapture(profile with { CredentialId = Guid.NewGuid() }));
            Assert.False(reopened.AllowsAutomaticCapture(profile with { TestPassed = false }));
            var local = new ModelProfile(ModelProvider.Ollama, "http://localhost:11434", "local", true, TestPassed: true);
            Assert.True(reopened.AllowsAutomaticCapture(local));
            Assert.False(reopened.AllowsAutomaticCapture(local with { LocalOnlyConfirmed = false }));

            File.WriteAllText(path, """{"SamplingSeconds":0,"IdleSeconds":300}""");
            Assert.Throws<JsonException>(() => file.Read());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
