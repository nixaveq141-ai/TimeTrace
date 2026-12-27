using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private ReportScheduleFile? reportScheduleFile;
    private IReadOnlyList<ReportSchedule> reportSchedules = [];
    private CancellationTokenSource? scheduledReportRequest;
    private string? activeScheduledReportId;
    private DateTimeOffset scheduleCheckAfter;

    private void LoadReportSchedule()
    {
        reportScheduleFile = new ReportScheduleFile(Path.ChangeExtension(historyPath, ".report-schedule.json"));
        try { reportSchedules = reportScheduleFile.Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ScheduleStatus.Text = "无法读取定时报告计划。可以重新保存设置。";
        }
        var reportSchedule = reportSchedules.FirstOrDefault();
        ScheduleEnabled.IsChecked = reportSchedules.Any(schedule => schedule.Enabled);
        ScheduleDaily.IsChecked = reportSchedules.Count == 0 || reportSchedules.Any(schedule => schedule.Period == ReportPeriod.Day);
        ScheduleWeekly.IsChecked = reportSchedules.Any(schedule => schedule.Period == ReportPeriod.Week);
        ScheduleMonthly.IsChecked = reportSchedules.Any(schedule => schedule.Period == ReportPeriod.Month);
        ScheduleTime.Text = (reportSchedule?.Time ?? new TimeOnly(9, 0)).ToString("HH:mm", CultureInfo.InvariantCulture);
        ScheduleAi.IsChecked = reportSchedule is { Enabled: true, UseAi: true };
    }

    private void ScheduleEnabledClicked(object sender, RoutedEventArgs args) =>
        ScheduleAi.IsChecked = ScheduleEnabled.IsChecked == true;

    private void OpenReportSchedule(object sender, RoutedEventArgs args)
    {
        var selected = ScheduleTemplate.SelectedItem as ScheduleTemplateOption;
        var reportSchedule = reportSchedules.FirstOrDefault();
        var options = Enum.GetValues<ReportTemplate>().Select(template =>
            new ScheduleTemplateOption(template, ReportDraft.TemplateLabel(template), null)).ToList();
        try
        {
            var templates = new ReportTemplateFile(Path.ChangeExtension(historyPath, ".report-templates.json")).Read();
            options.AddRange(templates.Select(template =>
                new ScheduleTemplateOption(template.BaseTemplate, template.Name, template)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ScheduleStatus.Text = "无法读取自定义模板。已保存的计划仍使用它的模板副本。";
        }
        var custom = selected?.Custom ?? (selected is null ? reportSchedule?.CustomTemplate : null);
        var basis = selected?.Template ?? reportSchedule?.Template ?? ReportTemplate.Work;
        var match = options.FirstOrDefault(item => item.Template == basis && item.Custom?.Id == custom?.Id);
        if (custom is not null && (match is null || match.Custom != custom))
        {
            match = new ScheduleTemplateOption(custom.BaseTemplate, $"{custom.Name}（已保存版本）", custom);
            options.Add(match);
        }
        ScheduleTemplate.ItemsSource = options;
        ScheduleTemplate.SelectedItem = match ?? options[0];
    }

    private void SaveReportScheduleClicked(object sender, RoutedEventArgs args)
    {
        if (reportScheduleFile is null || ScheduleTemplate.SelectedItem is not ScheduleTemplateOption template) return;
        var enabled = ScheduleEnabled.IsChecked == true;
        if (!TimeOnly.TryParseExact(ScheduleTime.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
        {
            if (enabled)
            {
                ScheduleStatus.Text = "请输入 24 小时制时间，例如 09:00。";
                ScheduleTime.Focus();
                return;
            }
            time = reportSchedules.FirstOrDefault()?.Time ?? new TimeOnly(9, 0);
            ScheduleTime.Text = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        var periods = new List<ReportPeriod>(3);
        if (ScheduleDaily.IsChecked == true) periods.Add(ReportPeriod.Day);
        if (ScheduleWeekly.IsChecked == true) periods.Add(ReportPeriod.Week);
        if (ScheduleMonthly.IsChecked == true) periods.Add(ReportPeriod.Month);
        if (enabled && periods.Count == 0)
        {
            ScheduleStatus.Text = "请至少选择一种报告频率。";
            ScheduleDaily.Focus();
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var schedules = periods.Select(period =>
        {
            var prior = reportSchedules.FirstOrDefault(item => item.Period == period);
            var since = enabled && prior is { Enabled: true } && prior.Time == time ? prior.EnabledSince : now;
            return new ReportSchedule(enabled, period, time, since, template.Template, template.Custom,
                enabled && ScheduleAi.IsChecked == true, prior?.LastRunId);
        }).ToArray();
        if (!reportSchedules.SequenceEqual(schedules))
        {
            if (!SaveReportSchedules(schedules)) return;
            scheduledReportRequest?.Cancel();
        }
        scheduleCheckAfter = default;
        ScheduleStatus.Text = enabled ? "计划已保存。" : "定时生成已关闭。";
    }

    private bool SaveReportSchedules(IReadOnlyList<ReportSchedule> schedules)
    {
        try { reportScheduleFile!.Save(schedules); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ScheduleStatus.Text = "无法保存定时报告计划，请重试。";
            return false;
        }
        reportSchedules = schedules;
        return true;
    }

    private async Task TickReportScheduleAsync(DateTimeOffset now)
    {
        if (stopping || scheduledReportRequest is not null || reportPreviewView?.IsGenerating == true ||
            now < scheduleCheckAfter)
            return;
        var zone = TimeZoneInfo.Local;
        var (schedule, pending) = reportSchedules.Select(item => (item, item.GetDue(now, zone)))
            .FirstOrDefault(item => item.Item2 is not null);
        if (pending is not { } due) return;

        scheduleCheckAfter = now.AddSeconds(20);
        using var request = new CancellationTokenSource();
        scheduledReportRequest = request;
        var token = request.Token;
        var attempt = Guid.NewGuid().ToString("N");
        var began = false;
        SqliteHistory? history = null;
        activeScheduledReportId = due.Id;
        try
        {
            history = History;
            var preview = await Task.Run(() => history.GetReportPreview(due.Range, includePending: false), token);
            token.ThrowIfCancellationRequested();
            if (!reportSchedules.Any(item => ReferenceEquals(item, schedule))) return;
            var custom = schedule.CustomTemplate;
            var selection = new ReportSelection(schedule.Period, null, null, null, false) { CustomTemplate = custom };
            var date = TimeZoneInfo.ConvertTime(due.Range.Start, zone);
            var title = custom?.Name ?? ReportDraft.TemplateLabel(schedule.Template);
            var templateVersion = custom is null ? ReportPreviewView.TemplateVersion(schedule.Template)
                : ReportPreviewView.CustomTemplateVersion(custom);
            var report = new ReportRecord(due.Id, due.Range.Start, due.Range.End, zone.Id,
                JsonSerializer.Serialize(selection), templateVersion, "", ReportStatuses.Generating)
            {
                Title = $"{title} · {date:yyyy-MM-dd} · 定时"
            };
            began = await Task.Run(() => history.TryBeginReport(report, attempt, now, preview.Evidence), token);
            token.ThrowIfCancellationRequested();
            if ((began || await Task.Run(() => history.GetReport(due.Id) is not null, token)) &&
                reportSchedules.Any(item => ReferenceEquals(item, schedule)))
            {
                var marked = reportSchedules.Select(item => ReferenceEquals(item, schedule)
                    ? item with { LastRunId = due.Id } : item).ToArray();
                // The report row already protects against duplicate generation after restart.
                if (!SaveReportSchedules(marked)) reportSchedules = marked;
                scheduleCheckAfter = default;
            }
            if (!began) return;
            ScheduleStatus.Text = "正在生成定时报告…";
            reportHistoryView?.Refresh();
            var draft = await Task.Run(() => new ReportDraft(preview, schedule.Template, zone, custom?.Name), token);
            var (body, message) = schedule.UseAi && preview.Evidence.Count > 0
                ? await GenerateAiReportAsync(draft, custom?.Instructions ?? "", token)
                : (await Task.Run(() => draft.Render(), token), "已生成本地事实汇总。");
            token.ThrowIfCancellationRequested();
            var saved = await Task.Run(() => history.TryFinishReport(due.Id, attempt, body, DateTimeOffset.UtcNow), token);
            ScheduleStatus.Text = saved && body is not null ? $"定时报告已保存。{message}" : "定时报告未完成，请查看报告历史。";
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error) ||
            (error is OperationCanceledException && token.IsCancellationRequested))
        {
            if (began && history is not null)
            {
                try { await Task.Run(() => history.TryFinishReport(due.Id, attempt, null, DateTimeOffset.UtcNow)); }
                catch (Exception finishError) when (ActivityTimelineView.IsStoreFailure(finishError)) { }
            }
            if (!token.IsCancellationRequested)
                ScheduleStatus.Text = began ? "定时报告失败，可在报告历史重试。" : "暂时无法读取活动库，将再次尝试。";
        }
        finally
        {
            activeScheduledReportId = null;
            scheduledReportRequest = null;
            if (!token.IsCancellationRequested) reportHistoryView?.Refresh();
        }
    }

    private sealed record ScheduleTemplateOption(ReportTemplate Template, string Label, CustomReportTemplate? Custom);
}
