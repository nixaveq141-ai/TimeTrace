using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed class ReportScheduleFile(string path)
{
    public IReadOnlyList<ReportSchedule> Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            var schedules = root.ValueKind switch
            {
                JsonValueKind.Object => new[] { root.Deserialize<ReportSchedule>() },
                JsonValueKind.Array => root.Deserialize<ReportSchedule[]>(),
                _ => null
            };
            if (schedules is null || schedules.Any(schedule => schedule is null ||
                schedule.Period is not (ReportPeriod.Day or ReportPeriod.Week or ReportPeriod.Month) ||
                !Enum.IsDefined(schedule.Template) || schedule.EnabledSince == default ||
                (schedule.CustomTemplate is { } template && (template.BaseTemplate != schedule.Template ||
                    string.IsNullOrWhiteSpace(template.Name) || template.Instructions is null))) ||
                schedules.DistinctBy(schedule => schedule!.Period).Count() != schedules.Length)
                throw new JsonException("Invalid report schedule.");
            return schedules.OfType<ReportSchedule>().ToArray();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void Save(IReadOnlyList<ReportSchedule> schedules) => ReportSettingsFile.Write(path, schedules);
}
