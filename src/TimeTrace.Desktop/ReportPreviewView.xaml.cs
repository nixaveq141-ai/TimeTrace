using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Storage;
using FilterOption = TimeTrace.Desktop.ActivityTimelineView.FilterOption;

namespace TimeTrace.Desktop;

public partial class ReportPreviewView : System.Windows.Controls.UserControl
{
    private static readonly FilterOption All = new(null, "全部");
    private static readonly FilterOption[] Categories = ActivityTimelineView.CategoryOptions
        .Where(item => ActivityCategories.IsClassified(item.Value)).ToArray();
    private readonly SqliteHistory history;
    private readonly TimeZoneInfo zone;
    private bool updating = true;
    private int revision;

    internal ReportPreviewView(SqliteHistory history, TimeZoneInfo zone, ReportGenerator generateReport,
        ReportRetry? retry = null, ReportTemplateFile? templateFile = null)
    {
        this.history = history;
        this.zone = zone;
        this.generateReport = generateReport;
        this.retry = retry;
        this.templateFile = templateFile;
        unfinished = retry is { AsNew: false } ? retry.Report : null;
        InitializeComponent();
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
        ReferenceDate.SelectedDate = StartDate.SelectedDate = today;
        EndDate.SelectedDate = today.AddDays(1);
        Period.ItemsSource = new PeriodOption[]
        {
            new(ReportPeriod.Day, "日报"), new(ReportPeriod.Week, "周报"),
            new(ReportPeriod.Month, "月报"), new(ReportPeriod.Custom, "自定义")
        };
        LoadTemplates();
        Category.ItemsSource = new[] { All }.Concat(Categories);
        SetActionOptions([], null);
        Period.SelectedIndex = Category.SelectedIndex = 0;
        IncludePending.IsChecked = true;
        if (retry is not null) ConfigureRetry(retry);
        updating = false;
        Loaded += LoadPreview;
    }

    private async void LoadPreview(object sender, RoutedEventArgs args)
    {
        Loaded -= LoadPreview;
        await RefreshAsync();
    }

    internal void CloseView()
    {
        revision++;
        generation?.Cancel();
    }

    private void PeriodChanged(object sender, RoutedEventArgs args)
    {
        if (updating) return;
        var custom = (Period.SelectedItem as PeriodOption)?.Value == ReportPeriod.Custom;
        CustomFields.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        ReferenceDateFields.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        InputChanged(sender, args);
    }

    private void CategoryChanged(object sender, RoutedEventArgs args)
    {
        if (updating) return;
        updating = true;
        IncludePending.IsChecked = Selected(Category.SelectedItem) is null;
        updating = false;
        InputChanged(sender, args);
    }

    private void InputChanged(object sender, RoutedEventArgs args)
    {
        if (updating) return;
        revision++;
        ClearResults();
        PreviewStatus.Text = "筛选条件已更改。请选择「更新预览」。";
        PreviewButton.IsEnabled = true;
    }

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await RefreshAsync();

    private void OpenTemplateCatalog(object sender, RoutedEventArgs args)
    {
        ReportTabs.SelectedItem = TemplateManager;
        TemplateManager.Focus();
        TemplateManager.BringIntoView();
    }

    private async void PreviousPeriodClicked(object sender, RoutedEventArgs args) => await MoveReferenceDateAsync(-1);

    private async void NextPeriodClicked(object sender, RoutedEventArgs args) => await MoveReferenceDateAsync(1);

    private async void TodayClicked(object sender, RoutedEventArgs args)
    {
        ReferenceDate.SelectedDate = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
        await RefreshAsync();
    }

    private async Task MoveReferenceDateAsync(int direction)
    {
        var date = ReferenceDate.SelectedDate ?? TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
        try
        {
            ReferenceDate.SelectedDate = ((PeriodOption)Period.SelectedItem).Value switch
            {
                ReportPeriod.Week => date.AddDays(7 * direction),
                ReportPeriod.Month => date.AddMonths(direction),
                _ => date.AddDays(direction)
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            PreviewStatus.Text = "无法继续切换日期。";
            return;
        }
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var request = ++revision;
        ClearResults();
        ReportRange range;
        try
        {
            range = ReadRange();
        }
        catch (ArgumentOutOfRangeException)
        {
            PreviewStatus.Text = "日期超出可预览范围。请选择更靠近当前的日期。";
            return;
        }
        catch (ArgumentException error)
        {
            PreviewStatus.Text = error.Message;
            return;
        }

        var category = Selected(Category.SelectedItem);
        var action = Selected(Action.SelectedItem);
        var includePending = IncludePending.IsChecked == true;
        PreviewStatus.Text = "正在读取活动依据…";
        PreviewButton.IsEnabled = false;
        try
        {
            var preview = await Task.Run(() => history.GetReportPreview(range, category, action, includePending));
            if (request != revision) return;
            updating = true;
            SetActionOptions(preview.ActionTags, action);
            updating = false;
            Display(preview);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (request == revision) PreviewStatus.Text = "无法读取本地活动库。请点击「更新预览」重试。";
        }
        finally
        {
            if (request == revision) PreviewButton.IsEnabled = true;
        }
    }

    private ReportRange ReadRange()
    {
        if (retry is not null) return new ReportRange(retry.Report.Start, retry.Report.End);
        var period = ((PeriodOption)Period.SelectedItem).Value;
        if (period != ReportPeriod.Custom)
        {
            if (ReferenceDate.SelectedDate is not { } reference) throw new ArgumentException("请选择基准日期。");
            return ReportRange.ForDate(period, DateOnly.FromDateTime(reference), zone);
        }

        var (start, startOffset) = ReadLocal(StartDate.SelectedDate, StartClock.Text);
        var (end, endOffset) = ReadLocal(EndDate.SelectedDate, EndClock.Text);
        return ReportRange.FromLocal(start, end, zone, startOffset, endOffset);
    }

    private static (DateTime Local, TimeSpan? Offset) ReadLocal(DateTime? date, string text)
    {
        if (date is { } day)
        {
            var input = text.Trim();
            if (TimeOnly.TryParseExact(input, ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var clock)) return (day.Date + clock.ToTimeSpan(), null);
            if (DateTimeOffset.TryParseExact($"{day:yyyy-MM-dd} {input}", ["yyyy-MM-dd H:mm zzz", "yyyy-MM-dd H:mm:ss zzz"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
                return (withOffset.DateTime, withOffset.Offset);
        }
        throw new ArgumentException("请填写起止日期和 24 小时制时间，例如 09:30。");
    }

    private void SetActionOptions(IEnumerable<ActivityTag> tags, string? selected)
    {
        var options = new[] { All }.Concat(BuiltInActivityTags.All.Concat(tags).DistinctBy(tag => tag.Id)
            .Select(tag => new FilterOption(tag.Id, tag.Name))).ToList();
        if (selected is not null && !options.Any(option => option.Value == selected) &&
            Action.SelectedItem is FilterOption previous) options.Add(previous);
        Action.ItemsSource = options;
        Action.SelectedItem = options.First(option => option.Value == selected);
    }

    private void Display(ReportPreview preview)
    {
        currentPreview = preview;
        AiButton.IsEnabled = LocalButton.IsEnabled = preview.Evidence.Count > 0 && !retryCompleted;
        RangeText.Text = $"{LocalClock(preview.Range.Start)} 至 {LocalClock(preview.Range.End)}（结束时间不含）";
        SetDurationCards(preview);
        EmptyEvidence.Visibility = preview.Evidence.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var count = $"纳入 {preview.Evidence.Count} 条 · 待确认 {preview.PendingCount} 条（纳入 {preview.IncludedPendingCount} 条）";
        PreviewStatus.Text = preview.Evidence.Count == 0 ? $"没有符合条件的活动。{count}" : count;
        EvidenceRows.ItemsSource = preview.Evidence.Select((row, index) => new PreviewRow(index + 1, LocalClock(row.FirstInRange),
            Categories.FirstOrDefault(option => option.Value == row.Activity.Category)?.Label ?? "未归类",
            row.Activity.Summary, row.EstimatedDuration == TimeSpan.Zero ? "—" : MainWindow.FormatDuration(row.EstimatedDuration),
            row.Activity.Status == ActivityStatuses.NeedsReview ? "待确认" : "已记录", row.Activity)).ToArray();
    }

    private void ClearResults()
    {
        currentPreview = null;
        AiButton.IsEnabled = LocalButton.IsEnabled = false;
        ClearDraft();
        RangeText.Text = SelectedEvidence.Text = "";
        SetDurationCards(null);
        EmptyEvidence.Visibility = Visibility.Collapsed;
        EvidenceRows.ItemsSource = null;
    }

    private void SetDurationCards(ReportPreview? preview)
    {
        DurationCards.ItemsSource = Categories.Select(option => new DurationCard(option.Label,
            preview is null ? "—" : MainWindow.FormatDurationCard(preview.ByCategory.GetValueOrDefault(option.Value!)))).ToArray();
    }

    private void EvidenceChanged(object sender, RoutedEventArgs args)
    {
        if (EvidenceRows.SelectedItem is not PreviewRow row)
        {
            SelectedEvidence.Text = "";
            return;
        }
        var actions = string.Join("、", row.Activity.Tags.Select(tag => tag.Name));
        SelectedEvidence.Text = string.Join(" · ", new[] { actions, row.Activity.Summary, row.Activity.Evidence }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
    }

    private static string? Selected(object? option) => (option as FilterOption)?.Value;
    private string LocalClock(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return local.ToString(zone.IsAmbiguousTime(local.DateTime) ? "yyyy-MM-dd HH:mm:ss zzz" : "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture);
    }

    private sealed record PeriodOption(ReportPeriod Value, string Label);
    private sealed record DurationCard(string Label, string Duration);
    private sealed record PreviewRow(int Number, string Start, string Category, string Summary, string Duration, string Status, ActivityRecord Activity);
}
