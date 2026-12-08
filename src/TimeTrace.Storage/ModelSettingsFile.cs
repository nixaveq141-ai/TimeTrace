using System.Text.Json;
using System.Text.Json.Serialization;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed class ModelSettingsFile(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ModelProvider>(allowIntegerValues: false) }
    };

    public ModelSettings? Read()
    {
        try
        {
            using var input = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize<ModelSettings>(input, Json);
            return settings is { Vision: not null, Report: not null }
                ? settings : throw new JsonException("Incomplete model settings.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public void Save(ModelSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, settings, Json);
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
