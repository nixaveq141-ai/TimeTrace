using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed class ReportTemplateFile(string path)
{
    public IReadOnlyList<CustomReportTemplate> Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var items = JsonSerializer.Deserialize<CustomReportTemplate[]>(stream);
            if (items is null || items.Any(item => item is null || item.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 60 || item.Name.Contains('\r') ||
                item.Name.Contains('\n') || !Enum.IsDefined(item.BaseTemplate) ||
                item.Instructions is null || item.Instructions.Length > 1000) ||
                items.DistinctBy(item => item.Id).Count() != items.Length)
                throw new JsonException("Invalid custom report templates.");
            return items;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void Save(IReadOnlyList<CustomReportTemplate> templates) => ReportSettingsFile.Write(path, templates);
}

internal static class ReportSettingsFile
{
    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, value);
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
