using System.Reflection;
using System.Runtime.Loader;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class InstallerUpgradeFixtureTests
{
    private const string ActivityId = "installer-upgrade-fixture";
    private const string Summary = "安装升级合成记录";

    [Fact]
    public void WritesAndReadsInstallerUpgradeFixture()
    {
        var mode = Environment.GetEnvironmentVariable("TIMETRACE_UPGRADE_FIXTURE_MODE");
        var directory = Environment.GetEnvironmentVariable("TIMETRACE_UPGRADE_FIXTURE_DIR");
        var install = Environment.GetEnvironmentVariable("TIMETRACE_UPGRADE_INSTALL_DIR");
        var temporary = directory is null;
        directory ??= Directory.CreateTempSubdirectory("TimeTrace-upgrade-fixture-").FullName;
        try
        {
            if (mode != "verify")
            {
                var history = new SqliteHistory(Path.Combine(directory, "history.db"));
                var start = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
                Assert.True(history.TryAddManualActivity(ActivityId, new(start, start.AddMinutes(5), "UTC",
                    ActivityCategories.Work, Summary, [])));
                new ModelSettingsFile(Path.Combine(directory, "model-settings.json")).Save(ModelSettings.Empty);
                new RecordingPreferencesFile(Path.Combine(directory, "recording-preferences.json"))
                    .Save(new(SamplingSeconds: 75));
            }

            if (mode == "verify") Assert.False(string.IsNullOrWhiteSpace(install));
            var assembly = install is not null
                ? new InstalledAssemblies(install).LoadFromAssemblyPath(Path.Combine(install, "TimeTrace.Storage.dll"))
                : typeof(SqliteHistory).Assembly;
            var historyType = assembly.GetType("TimeTrace.Storage.SqliteHistory", throwOnError: true)!;
            var activity = historyType.GetMethod("GetActivity")!.Invoke(
                Activator.CreateInstance(historyType, Path.Combine(directory, "history.db"), 5), [ActivityId]);
            Assert.NotNull(activity);
            Assert.Equal(Summary, activity.GetType().GetProperty("Summary")!.GetValue(activity));
            var model = ReadFile("ModelSettingsFile", "model-settings.json");
            Assert.NotNull(model);
            var vision = model.GetType().GetProperty("Vision")!.GetValue(model)!;
            Assert.Equal("None", vision.GetType().GetProperty("Provider")!.GetValue(vision)!.ToString());
            var recording = ReadFile("RecordingPreferencesFile", "recording-preferences.json");
            Assert.NotNull(recording);
            Assert.Equal(75, recording.GetType().GetProperty("SamplingSeconds")!.GetValue(recording));

            object? ReadFile(string typeName, string file)
            {
                var type = assembly.GetType("TimeTrace.Storage." + typeName, throwOnError: true)!;
                return type.GetMethod("Read")!.Invoke(Activator.CreateInstance(type, Path.Combine(directory, file)), null);
            }
        }
        finally
        {
            if (temporary)
            {
                foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
        }
    }

    private sealed class InstalledAssemblies(string directory) : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is not { } simple || !(simple.StartsWith("TimeTrace.", StringComparison.Ordinal) ||
                simple.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal) || simple == "Microsoft.Data.Sqlite"))
                return null;
            return LoadFromAssemblyPath(Path.Combine(directory, simple + ".dll"));
        }

        protected override nint LoadUnmanagedDll(string name)
        {
            var path = Path.Combine(directory, name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll");
            return File.Exists(path) ? LoadUnmanagedDllFromPath(path) : 0;
        }
    }
}
