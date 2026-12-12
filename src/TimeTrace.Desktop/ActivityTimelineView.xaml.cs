using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Storage;
using Visibility = System.Windows.Visibility;

namespace TimeTrace.Desktop;

public partial class ActivityTimelineView : System.Windows.Controls.UserControl
{
    internal sealed record FilterOption(string? Value, string Label);
    internal static readonly FilterOption[] CategoryOptions =
    [
        new(ActivityCategories.Work, "工作"), new(ActivityCategories.Study, "学习"),
        new(ActivityCategories.Life, "娱乐／生活"), new(ActivityCategories.Other, "其他"),
        new(ActivityCategories.Unclassified, "未归类")
    ];

    private static readonly FilterOption All = new(null, "全部");
    private readonly SqliteHistory history;
    private readonly TimeZoneInfo zone;
    private ActivityDay? snapshot;
    private int requestVersion;
    private bool updating = true;
    private bool closed;

    internal ActivityTimelineView(SqliteHistory history, DateOnly date, TimeZoneInfo zone, bool reviewOnly = false, string? activityId = null)
    {
        this.history = history;
        this.zone = zone;
        InitializeComponent();
        CategoryFilter.ItemsSource = new[] { All }.Concat(CategoryOptions);
        OriginFilter.ItemsSource = new FilterOption[]
        {
            All, new(ActivityOrigins.Screenshot, "截图识别"), new(ActivityOrigins.Manual, "人工补录"),
            new(ActivityOrigins.Foreground, "前台观察")
        };
        ActionFilter.ItemsSource = new[] { All };
        CategoryFilter.SelectedIndex = OriginFilter.SelectedIndex = ActionFilter.SelectedIndex = 0;
        ReviewFilter.IsChecked = reviewOnly;
        DayPicker.SelectedDate = date.ToDateTime(TimeOnly.MinValue);
        UpdateActions();
        updating = false;
        Loaded += async (_, _) => await ReloadAsync(activityId);
    }

    internal event Action? ActivitiesChanged;
    internal void CloseView() => closed = true;

    internal void ShowToday(DateOnly date, bool reviewOnly, string? activityId = null)
    {
        updating = true;
        CategoryFilter.SelectedIndex = OriginFilter.SelectedIndex = ActionFilter.SelectedIndex = 0;
        SearchInput.Clear();
        ReviewFilter.IsChecked = reviewOnly;
        DayPicker.SelectedDate = date.ToDateTime(TimeOnly.MinValue);
        updating = false;
        _ = ReloadAsync(activityId);
    }
    private DateOnly SelectedDay => DateOnly.FromDateTime(DayPicker.SelectedDate ?? DateTime.Today);
    private ActivityRecord? SelectedRecord => (RecordChoice.SelectedItem as RecordOption)?.Record;

    internal static bool IsStoreFailure(Exception error) =>
        error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException;

    private async Task ReloadAsync(string? activityId = null)
    {
        var version = ++requestVersion;
        var date = SelectedDay;
        snapshot = null;
        Rows.ItemsSource = null;
        DayTotals.Text = "";
        ListStatus.Text = "正在读取活动…";
        try
        {
            var day = await Task.Run(() => history.GetActivityDay(date, zone));
            if (closed || version != requestVersion) return;

            snapshot = day;
            updating = true;
            var currentTag = Value(ActionFilter.SelectedItem);
            var tags = BuiltInActivityTags.All.Concat(day.Activities.SelectMany(activity => activity.Tags))
                .DistinctBy(tag => tag.Id).Select(tag => new FilterOption(tag.Id, tag.Name));
            var options = new[] { All }.Concat(tags).ToArray();
            ActionFilter.ItemsSource = options;
            ActionFilter.SelectedItem = options.FirstOrDefault(option => option.Value == currentTag) ?? All;
            updating = false;
            DayTotals.Text = MainWindow.FormatTimelineTotals(day.Day, zone);
            ApplyFilter();
            if (activityId is not null) SelectActivity(activityId);
        }
        catch (Exception error) when (IsStoreFailure(error) || error is ArgumentException)
        {
            if (!closed && version == requestVersion) ListStatus.Text = "暂时无法读取活动，请重试。";
        }
    }

    private void SelectActivity(string id)
    {
        var entry = Rows.Items.OfType<GridEntry>().FirstOrDefault(row => row.Entry.Records.Any(record => record.Id == id));
        if (entry is null)
        {
            ListStatus.Text = "这条报告依据已移走或删除。";
            return;
        }

        Rows.SelectedItem = entry;
        Rows.ScrollIntoView(entry);
        RecordChoice.SelectedItem = RecordChoice.Items.OfType<RecordOption>().FirstOrDefault(option => option.Record.Id == id);
    }

    private void ApplyFilter()
    {
        if (updating || snapshot is not { } day) return;
        var filter = new ActivityTimelineFilter(Value(CategoryFilter.SelectedItem), Value(ActionFilter.SelectedItem),
            Value(OriginFilter.SelectedItem), ReviewFilter.IsChecked == true, SearchInput.Text);
        var visible = ActivityTimeline.Build(day, zone, filter).Select(entry => new GridEntry(entry, zone)).ToArray();
        Rows.ItemsSource = visible;
        ListStatus.Text = visible.Length > 0 ? $"显示 {visible.Length} 项" :
            filter.IsActive ? "没有符合条件的活动，可清除筛选。" : "这一天还没有活动，可以补录。";
    }

    private void ClearFiltersClicked(object sender, RoutedEventArgs args)
    {
        updating = true;
        CategoryFilter.SelectedIndex = OriginFilter.SelectedIndex = ActionFilter.SelectedIndex = 0;
        ReviewFilter.IsChecked = false;
        SearchInput.Clear();
        updating = false;
        ApplyFilter();
    }

    private void FilterChanged(object sender, RoutedEventArgs args) => ApplyFilter();
    private async void DateChanged(object sender, RoutedEventArgs args)
    {
        if (!updating) await ReloadAsync();
    }
    private async void RefreshClicked(object sender, RoutedEventArgs args) => await ReloadAsync();

    private void RowChanged(object sender, RoutedEventArgs args)
    {
        if (RecordChoice is null) return;
        if (Rows.SelectedItems.Count > 1)
        {
            RecordChoice.ItemsSource = null;
            RecordChoice.Visibility = RecordChoiceLabel.Visibility = Visibility.Collapsed;
            SelectedSummary.Text = $"已选 {Rows.SelectedItems.Count} 行，包含 {SelectedBatch().Length} 条原始活动。";
            UpdateActions();
            return;
        }
        var row = Rows.SelectedItem as GridEntry;
        var options = row?.Entry.Records.Select(record => new RecordOption(record,
            $"{TimeZoneInfo.ConvertTime(record.Start, zone):MM-dd HH:mm:ss} · {record.Summary}")).ToArray() ?? [];
        RecordChoice.ItemsSource = options;
        RecordChoice.SelectedIndex = options.Length == 1 ? 0 : -1;
        RecordChoice.Visibility = RecordChoiceLabel.Visibility = options.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        SelectedSummary.Text = options.Length > 1 ? $"{row!.Entry.Summary}\n请选择要编辑或删除的原始记录。" : row?.Entry.Summary ?? "";
        UpdateActions();
    }

    private void RecordChanged(object sender, RoutedEventArgs args) => UpdateActions();

    private void UpdateActions()
    {
        if (EditButton is not null)
            EditButton.IsEnabled = DeleteButton.IsEnabled = Rows.SelectedItems.Count == 1 && SelectedRecord is not null;
        if (BatchButton is not null) BatchButton.IsEnabled = SelectedBatch().Length > 0;
    }

    private ActivityRecord[] SelectedBatch() => Rows.SelectedItems.OfType<GridEntry>()
        .SelectMany(row => row.Entry.Records).DistinctBy(record => record.Id).ToArray();

    private async void BatchClicked(object sender, RoutedEventArgs args)
    {
        var records = SelectedBatch();
        if (records.Length == 0) return;
        var dialog = new ActivityBatchWindow(history, records) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            await AfterWriteAsync();
            if (!closed) ListStatus.Text = $"已更新 {dialog.UpdatedCount} 条活动。";
        }
        else if (dialog.HasConflict) await ReloadAsync();
    }

    private async void AddClicked(object sender, RoutedEventArgs args)
    {
        var id = Guid.NewGuid().ToString("N");
        var dialog = new ActivityEditWindow(null, SelectedDay, zone, changes => history.TryAddManualActivity(id, changes)) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) await AfterWriteAsync();
    }

    private async void EditClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedRecord is not { } activity) return;
        var overlaps = activity.End > activity.Start && snapshot?.Activities.Any(other =>
            other.Id != activity.Id && other.End > other.Start &&
            other.Start < activity.End && other.End > activity.Start) == true;
        var dialog = new ActivityEditWindow(activity, SelectedDay, zone,
            changes => history.TryReviseActivity(activity.Id, activity.Revision, changes), overlaps) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) await AfterWriteAsync();
    }

    private async void DeleteClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedRecord is not { } activity) return;
        if (!NoticeWindow.Confirm(Window.GetWindow(this), "删除活动",
                "删除这条活动？已保存或已导出的报告可能仍含有该活动文字。", "删除", destructive: true))
            return;

        try
        {
            var removed = history.TryDeleteActivity(activity.Id, activity.Revision);
            if (removed) await AfterWriteAsync();
            else
            {
                await ReloadAsync();
                ListStatus.Text = "记录已更改或删除，列表已刷新。";
            }
        }
        catch (Exception error) when (IsStoreFailure(error))
        {
            ListStatus.Text = "暂时无法删除活动，请重试。";
        }
    }

    private async Task AfterWriteAsync()
    {
        ActivitiesChanged?.Invoke();
        await ReloadAsync();
    }

    internal static string OriginLabel(string origin) => origin switch
    {
        ActivityOrigins.Screenshot => "截图识别",
        ActivityOrigins.Manual => "人工补录",
        ActivityOrigins.Foreground => "前台观察",
        _ => origin
    };

    private static string? Value(object? option) => (option as FilterOption)?.Value;

    private sealed record RecordOption(ActivityRecord Record, string Label);

    private sealed class GridEntry(ActivityTimelineEntry entry, TimeZoneInfo zone)
    {
        public ActivityTimelineEntry Entry { get; } = entry;
        public string ClockRange
        {
            get
            {
                var start = TimeZoneInfo.ConvertTime(Entry.Start, zone);
                var end = TimeZoneInfo.ConvertTime(Entry.End, zone);
                var endFormat = end.Date == start.Date ? "HH:mm:ss" : "MM-dd HH:mm:ss";
                return $"{Clock(start, "HH:mm:ss")} – {Clock(end, endFormat)}";
            }
        }
        public string Category => CategoryOptions.FirstOrDefault(option => option.Value == Entry.Category)?.Label ?? Entry.Category;
        public string Actions => string.Join("、", Entry.Tags.Select(tag => tag.Name));
        public string Summary => Entry.Summary ?? Entry.Application ?? MainWindow.TimelineStatusLabel(Entry.Status);
        public string Origin => Entry.Records.Count == 0 ? OriginLabel(ActivityOrigins.Foreground) :
            string.Join("／", Entry.Records.Select(record => OriginLabel(record.Origin)).Distinct());
        public string Status => Entry.Status == ActivityStatuses.Completed ?
            Entry.IsCounted ? (Entry.Records.Any(record => record.IsUserRevised) ? "已修订" : "已记录") : "未计入时长" :
            MainWindow.TimelineStatusLabel(Entry.Status);
        private string Clock(DateTimeOffset local, string format) =>
            local.ToString(zone.IsAmbiguousTime(local.DateTime) ? $"{format} zzz" : format);
    }
}
