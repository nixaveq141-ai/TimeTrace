using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed record RecordingPreferences(bool RestoreState = false, RecordingState LastState = RecordingState.NotStarted)
{
    public RecordingState InitialState => RestoreState && LastState is RecordingState.Recording or RecordingState.Paused
        ? LastState : RecordingState.NotStarted;
}

public sealed class RecordingPreferencesFile(string path)
{
    public RecordingPreferences Read()
    {
        try
        {
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize<RecordingPreferences>(input) ??
                throw new JsonException("Missing recording preferences.");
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
