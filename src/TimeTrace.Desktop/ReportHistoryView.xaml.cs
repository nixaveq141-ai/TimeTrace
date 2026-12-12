using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using TimeTrace.Core;
using TimeTrace.Storage;

namespace TimeTrace.Desktop;

public partial class ReportHistoryView : System.Windows.Controls.UserControl
{
    private readonly SqliteHistory history;
    private readonly Func<string?> activeReport;
    private readonly Func<ReportRetry, bool> retryReport;
    private readonly Func<string, Task<bool>> showSource;
    private int listRevision;
    private int detailRevision;
    private bool closed;
    private bool updatingList;
    private bool openingSource;
    private ReportRetry? retry;

    internal ReportHistoryView(SqliteHistory history, Func<string?> activeReport,
        Func<ReportRetry, bool> retryReport, Func<string, Task<bool>> showSource)
    {
        this.history = history;
        this.activeReport = activeReport;
        this.retryReport = retryReport;
        this.showSource = showSource;
        InitializeComponent();
        InitializeFilters();
    }

    internal void CloseView() => closed = true;

    internal void Refresh()
    {
        if (!closed) _ = RefreshAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        var version = ++listRevision;
        ListStatus.Text = "正在读取报告…";
        try
        {
            var requested = filter;
            var reports = await Task.Run(() => history.ListReports(requested.Query));
            if (closed || version != listRevision) return;
            if (requested == DefaultFilter) SetTemplateOptions(reports.Select(item => item.TemplateVersion));
            var selectedId = (Reports.SelectedItem as HistoryRow)?.Item.Id;
            var active = activeReport();
            var rows = reports.Where(item => requested.Active is null || (item.Id == active) == requested.Active)
                .Select(item => new HistoryRow(item, item.Title ?? TemplateLabel(item.TemplateVersion), TemplateLabel(item.TemplateVersion),
                FormatRange(item.Start, item.End, StoredZone(item.TimeZone)),
                item.GeneratedAt is { } generated ? Clock(generated, TimeZoneInfo.Local) : "—",
                StatusLabel(item.Status, active == item.Id))).ToArray();
            updatingList = true;
            Reports.ItemsSource = rows;
            Reports.SelectedItem = rows.FirstOrDefault(row => row.Item.Id == selectedId) ?? rows.FirstOrDefault();
            updatingList = false;
            ListStatus.Text = rows.Length > 0 ? $"共 {rows.Length} 份报告或生成任务。" :
                requested == DefaultFilter ? "还没有报告。请从侧栏进入「生成报告」。" : "没有符合筛选条件的报告。";
            await ReloadDetailAsync();
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error))
        {
            if (!closed && version == listRevision) ListStatus.Text = "暂时无法读取报告历史，请刷新重试。";
        }
    }

    private async void ReportChanged(object sender, RoutedEventArgs args)
    {
        if (!updatingList) await ReloadDetailAsync();
    }

    private async Task ReloadDetailAsync()
    {
        var version = ++detailRevision;
        retry = regenerate = null;
        selectedReport = null;
        UpdateReportActions();
        ReportMetadata.Text = DetailStatus.Text = "";
        Body.Clear();
        Sources.ItemsSource = null;
        DetailTabs.IsEnabled = false;
        if (Reports.SelectedItem is not HistoryRow row) return;

        try
        {
            var stored = await Task.Run(() => history.GetReport(row.Item.Id));
            if (closed || version != detailRevision) return;
            if (stored is null)
            {
                DetailStatus.Text = "报告已不存在，请刷新列表。";
                return;
            }

            Display(stored);
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error))
        {
            if (!closed && version == detailRevision) DetailStatus.Text = "暂时无法读取报告详情，请刷新重试。";
        }
    }

    private void Display(StoredReport stored)
    {
        var report = stored.Report;
        selectedReport = report;
        var selection = ReadSelection(report.FilterJson);
        var isActive = activeReport() == report.Id;
        var status = StatusLabel(report.Status, isActive);
        var period = selection?.Period switch
        {
            ReportPeriod.Day => "日报",
            ReportPeriod.Week => "周报",
            ReportPeriod.Month => "月报",
            ReportPeriod.Custom => "自定义",
            _ => "旧版报告"
        };
        var category = ActivityTimelineView.CategoryOptions.FirstOrDefault(option => option.Value == selection?.Category)?.Label
            ?? selection?.Category ?? "全部";
        var action = selection?.ActionLabel ?? selection?.ActionId ?? "全部";
        var pending = selection is null ? "—" : selection.IncludePending ? "纳入" : "排除";
        ReportMetadata.Text = $"{DisplayTitle(report)} · {period} · {status} · {report.TimeZone}\n" +
            $"{FormatRange(report.Start, report.End, StoredZone(report.TimeZone))}（结束时间不含）\n" +
            $"归属 {category} · 动作 {action} · 待确认 {pending}";
        Body.Text = report.Status == ReportStatuses.Completed || report.Body.Length > 0 ? report.Body : "此任务还没有保存成稿。";
        Sources.ItemsSource = stored.Sources.Select(source => new SourceRow(
            source.ActivityId, source.Number?.ToString(CultureInfo.InvariantCulture) ?? "—",
            source.CurrentSummary ?? source.ActivityId ?? "—", source.ActivityRevision,
            source.ActivityId is null ? "已删除" : source.CurrentRevision > source.ActivityRevision ? "已修订" : "可查看")).ToArray();
        DetailTabs.IsEnabled = true;
        var snapshot = selection?.CustomTemplate;
        var matchingSnapshot = snapshot is not null && Enum.IsDefined(snapshot.BaseTemplate) &&
            ReportPreviewView.CustomTemplateVersion(snapshot) == report.TemplateVersion;
        var savedTemplate = matchingSnapshot ? snapshot!.BaseTemplate : ReadTemplate(report.TemplateVersion);
        if (!isActive && selection is not null && savedTemplate is { } template)
        {
            if (report.Status == ReportStatuses.Completed)
                regenerate = new ReportRetry(report, selection, template, AsNew: true);
            else if (report.AttemptId is not null && report.Status is ReportStatuses.Failed or ReportStatuses.Generating)
                retry = new ReportRetry(report, selection, template);
        }
        UpdateReportActions();
    }

    private void SourceChanged(object sender, RoutedEventArgs args) =>
        JumpButton.IsEnabled = !openingSource && Sources.SelectedItem is SourceRow { ActivityId: not null };

    private async void JumpClicked(object sender, RoutedEventArgs args) => await JumpAsync();

    private async void SourceDoubleClicked(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject element &&
            System.Windows.Controls.ItemsControl.ContainerFromElement(Sources, element) is System.Windows.Controls.DataGridRow)
            await JumpAsync();
    }

    private async Task JumpAsync()
    {
        if (openingSource || Sources.SelectedItem is not SourceRow { ActivityId: { } id }) return;
        openingSource = true;
        JumpButton.IsEnabled = false;
        try
        {
            if (!await showSource(id) && !closed) await RefreshAsync();
        }
        catch (Exception error) when (ActivityTimelineView.IsStoreFailure(error))
        {
            if (!closed) DetailStatus.Text = "暂时无法打开这条活动。";
        }
        finally
        {
            openingSource = false;
            if (!closed) JumpButton.IsEnabled = Sources.SelectedItem is SourceRow { ActivityId: not null };
        }
    }

    private void RetryClicked(object sender, RoutedEventArgs args)
    {
        if (retry is { } item && !retryReport(item)) DetailStatus.Text = "当前已有报告正在生成，可完成后再重试。";
    }

    private static ReportSelection? ReadSelection(string json)
    {
        try
        {
            using var data = JsonDocument.Parse(json);
            return data.RootElement.ValueKind == JsonValueKind.Object && data.RootElement.TryGetProperty("Period", out _)
                ? data.RootElement.Deserialize<ReportSelection>() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string StatusLabel(string status, bool active) => status switch
    {
        ReportStatuses.Completed => "已完成",
        ReportStatuses.Failed => "失败",
        ReportStatuses.Generating => active ? "生成中" : "已中断",
        _ => status
    };

    private static ReportTemplate? ReadTemplate(string version) =>
        Enum.GetValues<ReportTemplate>().Where(template => ReportPreviewView.TemplateVersion(template) == version)
            .Select(template => (ReportTemplate?)template).FirstOrDefault();

    private static string TemplateLabel(string version) =>
        ReadTemplate(version) is { } template ? ReportDraft.TemplateLabel(template)
        : version.Split('/', 3) is ["custom", _, var name] ? name : version;

    internal static TimeZoneInfo StoredZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    private static string FormatRange(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone) =>
        $"{Clock(start, zone)} 至 {Clock(end, zone)}";

    private static string Clock(DateTimeOffset time, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(time, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private sealed record HistoryRow(ReportListItem Item, string Title, string Template, string Range, string Generated, string Status);
    private sealed record SourceRow(string? ActivityId, string Number, string Summary, int Revision, string Status);
}
