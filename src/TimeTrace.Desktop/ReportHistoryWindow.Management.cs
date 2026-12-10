using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using TimeTrace.Core;

namespace TimeTrace.Desktop;

public partial class ReportHistoryWindow
{
    private static readonly HistoryFilter DefaultFilter = new(new ReportHistoryQuery(), null);
    private HistoryFilter filter = DefaultFilter;
    private ReportRetry? regenerate;
    private ReportRecord? selectedReport;
    private bool exporting;
    private bool deleting;

    private void InitializeFilters()
    {
        SetTemplateOptions([]);
        StateFilter.ItemsSource = new FilterOption[]
        {
            new(null, "全部"), new(ReportStatuses.Completed, "已完成"), new(ReportStatuses.Failed, "失败"),
            new(ReportStatuses.Generating, "生成中", true), new(ReportStatuses.Generating, "已中断", false)
        };
        TemplateFilter.SelectedIndex = StateFilter.SelectedIndex = 0;
    }

    private void SetTemplateOptions(IEnumerable<string> existing)
    {
        var selected = (TemplateFilter.SelectedItem as FilterOption)?.Value;
        var versions = Enum.GetValues<ReportTemplate>().Select(ReportPreviewWindow.TemplateVersion).Concat(existing).Distinct();
        var options = new[] { new FilterOption(null, "全部") }.Concat(versions.Select(version =>
            new FilterOption(version, TemplateLabel(version)))).ToArray();
        TemplateFilter.ItemsSource = options;
        TemplateFilter.SelectedItem = options.FirstOrDefault(item => item.Value == selected) ?? options[0];
    }

    private void FilterDateInvalid(object sender, DatePickerDateValidationErrorEventArgs args) =>
        ListStatus.Text = "请输入有效日期。";

    private async void ApplyFiltersClicked(object sender, RoutedEventArgs args)
    {
        if (FromDate.SelectedDate > ThroughDate.SelectedDate)
        {
            ListStatus.Text = "结束日期必须等于或晚于起始日期。";
            return;
        }

        var zone = TimeZoneInfo.Local;
        DateTimeOffset? start;
        DateTimeOffset? end;
        try
        {
            start = FromDate.SelectedDate is { } from ? TimelineStatistics.GetDayRange(DateOnly.FromDateTime(from), zone).Start : null;
            end = ThroughDate.SelectedDate is { } through ? TimelineStatistics.GetDayRange(DateOnly.FromDateTime(through), zone).End : null;
        }
        catch (ArgumentException)
        {
            ListStatus.Text = "日期超出可筛选范围。";
            return;
        }

        var template = (FilterOption)TemplateFilter.SelectedItem;
        var status = (FilterOption)StateFilter.SelectedItem;
        var keyword = KeywordFilter.Text.Trim();
        filter = new HistoryFilter(new ReportHistoryQuery(start, end, template.Value,
            keyword.Length > 0 ? keyword : null, status.Value), status.Active);
        await RefreshAsync();
    }

    private async void ClearFiltersClicked(object sender, RoutedEventArgs args)
    {
        FromDate.SelectedDate = ThroughDate.SelectedDate = null;
        TemplateFilter.SelectedIndex = StateFilter.SelectedIndex = 0;
        KeywordFilter.Clear();
        filter = DefaultFilter;
        await RefreshAsync();
    }

    private void UpdateReportActions()
    {
        var completed = selectedReport?.Status == ReportStatuses.Completed;
        EditButton.IsEnabled = CopyButton.IsEnabled = completed && !deleting;
        ExportButton.IsEnabled = completed && !exporting && !deleting;
        RegenerateButton.IsEnabled = regenerate is not null && !deleting;
        RetryButton.IsEnabled = retry is not null && !deleting;
        DeleteButton.IsEnabled = !deleting && selectedReport is { } report && report.Id != activeReport();
    }

    private async void EditClicked(object sender, RoutedEventArgs args)
    {
        if (deleting || selectedReport is not { Status: ReportStatuses.Completed } report) return;
        var editor = new ReportEditWindow(history, report, DisplayTitle(report)) { Owner = this };
        if (editor.ShowDialog() != true || closed) return;
        selectedReport = null;
        UpdateReportActions();
        await RefreshAsync();
    }

    private void RegenerateClicked(object sender, RoutedEventArgs args)
    {
        if (!deleting && regenerate is { } item && !retryReport(item))
            DetailStatus.Text = "当前已有报告正在生成，可完成后再试。";
    }

    private void CopyClicked(object sender, RoutedEventArgs args)
    {
        if (deleting || selectedReport is not { Status: ReportStatuses.Completed } report) return;
        try
        {
            System.Windows.Clipboard.SetText(FormatDocument(DisplayTitle(report), report.Body, markdown: false),
                System.Windows.TextDataFormat.UnicodeText);
            DetailStatus.Text = "已复制标题和正文。";
        }
        catch (ExternalException)
        {
            DetailStatus.Text = "暂时无法访问剪贴板，请重试。";
        }
    }

    private async void ExportClicked(object sender, RoutedEventArgs args)
    {
        if (exporting || deleting || selectedReport is not { Status: ReportStatuses.Completed } report) return;
        var title = DisplayTitle(report);
        var fileName = string.Join("_", title.Split(Path.GetInvalidFileNameChars())).TrimEnd('.', ' ');
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出报告",
            FileName = $"TimeTrace - {fileName}",
            Filter = "Markdown 文档 (*.md)|*.md|纯文本 (*.txt)|*.txt",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        exporting = true;
        UpdateReportActions();
        try
        {
            var extension = Path.GetExtension(dialog.FileName);
            var markdown = extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                (!extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) && dialog.FilterIndex == 1);
            await WriteExportAsync(dialog.FileName, FormatDocument(title, report.Body, markdown));
            if (!closed && selectedReport?.Id == report.Id) DetailStatus.Text = "报告已导出。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!closed) DetailStatus.Text = "无法写入导出文件，请检查保存位置后重试。";
        }
        finally
        {
            exporting = false;
            if (!closed) UpdateReportActions();
        }
    }

    private async void DeleteClicked(object sender, RoutedEventArgs args)
    {
        if (deleting || selectedReport is not { } report || report.Id == activeReport()) return;
        var choice = System.Windows.MessageBox.Show(this,
            $"删除「{DisplayTitle(report)}」及其报告引用？原活动仍可在时间线查看。",
            "删除报告", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (choice != MessageBoxResult.Yes || report.Id == activeReport()) return;

        deleting = true;
        UpdateReportActions();
        try
        {
            var deleted = await Task.Run(() => history.TryDeleteReport(report));
            if (closed) return;
            await RefreshAsync();
            if (!closed) DetailStatus.Text = deleted ? "报告已删除。" : "报告已变化，请核对最新内容后重试。";
        }
        catch (Exception error) when (ActivityTimelineWindow.IsStoreFailure(error))
        {
            if (!closed) DetailStatus.Text = "暂时无法删除报告，请重试。";
        }
        finally
        {
            deleting = false;
            if (!closed) UpdateReportActions();
        }
    }

    private static string DisplayTitle(ReportRecord report) => report.Title ?? TemplateLabel(report.TemplateVersion);

    internal static string FormatDocument(string title, string body, bool markdown)
    {
        if (!markdown) return $"{title}\n\n{body}";

        var heading = new StringBuilder("# ");
        foreach (var ch in title)
        {
            if ("\\`*_{}[]<>()#+-.!|&~".Contains(ch)) heading.Append('\\');
            heading.Append(ch);
        }
        return heading.Append("\n\n").Append(body).ToString();
    }

    internal static async Task WriteExportAsync(string path, string text)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(directory, $".timetrace-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private sealed record FilterOption(string? Value, string Label, bool? Active = null);
    private sealed record HistoryFilter(ReportHistoryQuery Query, bool? Active);
}
