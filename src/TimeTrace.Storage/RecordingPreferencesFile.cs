using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed record RecordingPreferences(bool RestoreState = false, RecordingState LastState = RecordingState.NotStarted,
    int SamplingSeconds = SamplingSchedule.DefaultIntervalSeconds, int IdleSeconds = SamplingSchedule.DefaultIdleSeconds,
    string[]? DisplayIds = null, ModelProfile? CloudConsent = null, bool CloudContextConfirmed = false)
{
    public CapturePlan? CapturePlan { get; init; }

    public RecordingState InitialState => RestoreState && LastState is RecordingState.Recording or RecordingState.Paused
        ? LastState : RecordingState.NotStarted;

    public bool AllowsAutomaticCapture(ModelProfile profile) =>
        profile.TestPassed && (profile.Provider switch
        {
            ModelProvider.Ollama => profile.LocalOnlyConfirmed,
            ModelProvider.Cloud => CloudContextConfirmed && profile == CloudConsent,
            _ => false
        });
}

public sealed class RecordingPreferencesFile(string path)
{
    public RecordingPreferences Read()
    {
        try
        {
            using var input = File.OpenRead(path);
            var preferences = JsonSerializer.Deserialize<RecordingPreferences>(input);
            return preferences is not null && SamplingSchedule.ValidIntervals(preferences.SamplingSeconds, preferences.IdleSeconds) &&
                preferences.CapturePlan is not { IsValid: false }
                ? preferences : throw new JsonException("Invalid recording preferences.");
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            return new();
        }
    }

    public void Save(RecordingPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, preferences);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
