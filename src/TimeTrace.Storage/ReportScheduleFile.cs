using System.Text.Json;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed class ReportScheduleFile(string path)
{
    public ReportSchedule? Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var schedule = JsonSerializer.Deserialize<ReportSchedule>(stream);
            if (schedule is null || schedule.Period is not (ReportPeriod.Day or ReportPeriod.Week or ReportPeriod.Month) ||
                !Enum.IsDefined(schedule.Template) || schedule.EnabledSince == default ||
                (schedule.CustomTemplate is { } template && (template.BaseTemplate != schedule.Template ||
                    string.IsNullOrWhiteSpace(template.Name) || template.Instructions is null)))
                throw new JsonException("Invalid report schedule.");
            return schedule;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void Save(ReportSchedule schedule) => ReportSettingsFile.Write(path, schedule);
}
