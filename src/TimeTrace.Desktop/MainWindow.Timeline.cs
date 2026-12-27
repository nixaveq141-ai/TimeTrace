using System.Diagnostics;
using System.Windows;
using TimeTrace.Core;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Desktop;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private readonly TimelineObserver timelineObserver = new();
    private readonly TimelineObservationWrites observationWrites = new();
    private string? savedObservationId;
    private int timelineQueryVersion;
    private ActivityTimelineView? activityTimelineView;

    private void OpenActivityTimeline(object sender, RoutedEventArgs args)
    {
        if (activityTimelineView is null) ShowTodayTimeline(reviewOnly: false);
    }
    private void OpenReviewActivities(object sender, RoutedEventArgs args) => ShowTodayTimeline(reviewOnly: true);

    private void ShowTodayTimeline(bool reviewOnly)
    {
        var zone = TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        ShowTimeline(today, zone, reviewOnly);
    }

    private void ShowTimeline(DateOnly date, TimeZoneInfo zone, bool reviewOnly, string? activityId = null)
    {
        if (activityTimelineView is { } existing)
        {
            existing.ShowToday(date, reviewOnly, activityId);
            TodayTimelineButton.IsChecked = true;
            return;
        }

        try
        {
            var view = new ActivityTimelineView(History, date, zone, reviewOnly, activityId);
            activityTimelineView = view;
            view.ActivitiesChanged += async () =>
            {
                RequestOverviewRefresh(force: true);
                reportHistoryView?.Refresh();
                reportPreviewView?.RefreshAfterActivityChange();
                await RefreshTimelineAsync();
            };
            TimelinePage.Content = view;
            TodayTimelineButton.IsChecked = true;
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            OverviewNavigation.IsChecked = true;
            NoticeWindow.Inform(this, "活动时间线", "暂时无法打开本地活动库，请重试。");
        }
    }

    private void ObserveTimeline(DesktopAvailability availability, TimeSpan? idle = null, bool foregroundBoundary = false)
    {
        var now = DateTimeOffset.UtcNow;
        nint window = 0;
        string? application = null;
        string? status = null;
        if (Recording.State == RecordingState.Paused)
        {
            status = ActivityStatuses.Paused;
        }
        else if (Recording.State == RecordingState.Recording && IsCapturePlanOpen(now))
        {
            status = availability switch
            {
                DesktopAvailability.Locked => ActivityStatuses.Locked,
                DesktopAvailability.Suspended => ActivityStatuses.Suspended,
                DesktopAvailability.Ready => ActivityStatuses.Unknown,
                _ => ActivityStatuses.DesktopUnavailable
            };

            if (status == ActivityStatuses.Unknown)
            {
                var foreground = foregroundBoundary ? desktopMonitor?.LastForegroundEvent.Application :
                    desktopMonitor?.GetForegroundApplication();
                if (excludedApplications is not { } rules || exclusionsDirty || IsExcludedApplication(foreground, rules))
                {
                    status = ActivityStatuses.PrivacyBlocked;
                }
                else if (idle is null)
                {
                    status = ActivityStatuses.DesktopUnavailable;
                }
                else if (!SamplingSchedule.InputRecentlyActive(idle, recordingPreferences.IdleSeconds))
                {
                    status = ActivityStatuses.Idle;
                }
                else
                {
                    window = foregroundBoundary ? desktopMonitor?.LastForegroundEvent.Window ?? 0 :
                        desktopMonitor?.ForegroundWindow ?? 0;
                    application = AllowedApplication(foreground, rules);
                }
            }
        }

        var observations = timelineObserver.Observe(now, Environment.TickCount64, TimeZoneInfo.Local.Id,
            status, window, application, foregroundBoundary);
        try
        {
            if (observationWrites.Save(observations, batch => History.SaveTimelineObservations(batch)))
                savedObservationId = status == ActivityStatuses.Unknown ? timelineObserver.CurrentId : null;
        }
        catch (Exception error) when (IsHistoryFailure(error))
        {
            savedObservationId = null;
            Debug.WriteLine(error.GetType().Name);
        }
    }

    private string? ObserveCaptureTarget(CaptureTarget target)
    {
        RefreshDesktopStatus();
        return savedObservationId == timelineObserver.CurrentId &&
            excludedApplications is { } rules && AllowedApplication(desktopMonitor?.GetForegroundApplication(), rules) is not null &&
            desktopMonitor?.MatchesForegroundTarget(target) == true ? savedObservationId : null;
    }

    private void SaveCaptureBoundary(CaptureEvent source, Exception error)
    {
        if (source.ObservationId is null) return;
        var status = error is CapturePrivacyException ? ActivityStatuses.PrivacyBlocked : ActivityStatuses.CaptureFailed;
        try
        {
            History.TryAddCaptureEvent(source with { Type = CaptureEventTypes.Skipped, ReasonCode = status, Application = null });
        }
        catch (Exception failure) when (IsHistoryFailure(failure))
        {
            Debug.WriteLine(failure.GetType().Name);
        }
    }

    private async void TimelineOpened(object sender, RoutedEventArgs args)
    {
        TimelineDate.SelectedDate ??= DateTime.Today;
        await RefreshTimelineAsync();
    }

    private async void TimelineRefreshClicked(object sender, RoutedEventArgs args) => await RefreshTimelineAsync();

    private async Task RefreshTimelineAsync()
    {
        var query = ++timelineQueryVersion;
        TimelineResults.Visibility = Visibility.Collapsed;
        TimelineStatus.Text = "正在读取时长统计…";
        try
        {
            var date = DateOnly.FromDateTime(TimelineDate.SelectedDate ?? DateTime.Today);
            var zone = TimeZoneInfo.Local;
            RefreshDesktopStatus();
            var store = History;
            var day = await Task.Run(() => store.GetTimelineDay(date, zone));
            if (query != timelineQueryVersion) return;

            var categories = day.ByCategory;
            TimelineResultDate.Text = FormatTimelineDate(day, zone);
            TimelineWork.Text = FormatDurationCard(categories.GetValueOrDefault(ActivityCategories.Work));
            TimelineStudy.Text = FormatDurationCard(categories.GetValueOrDefault(ActivityCategories.Study));
            TimelineLife.Text = FormatDurationCard(categories.GetValueOrDefault(ActivityCategories.Life));
            TimelineOther.Text = FormatDurationCard(categories.GetValueOrDefault(ActivityCategories.Other));
            TimelineObserved.Text = $"活动观察时长 {FormatDuration(day.ActiveObservationDuration)}";
            TimelineCoverage.Text = FormatTimelineCoverage(day);
            TimelineStatus.Text = "";
            TimelineResults.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (IsHistoryFailure(error) || error is ArgumentException)
        {
            if (query == timelineQueryVersion) TimelineStatus.Text = "暂时无法读取这一天的统计。";
        }
    }

    internal static string FormatTimelineTotals(TimelineDay day, TimeZoneInfo zone)
    {
        var category = day.ByCategory;
        var totals = new[]
        {
            $"活动观察时长 {FormatDuration(day.ActiveObservationDuration)}",
            $"工作 {FormatDuration(category.GetValueOrDefault(ActivityCategories.Work))}",
            $"学习 {FormatDuration(category.GetValueOrDefault(ActivityCategories.Study))}",
            $"娱乐／生活 {FormatDuration(category.GetValueOrDefault(ActivityCategories.Life))}",
            $"其他 {FormatDuration(category.GetValueOrDefault(ActivityCategories.Other))}"
        };
        return $"{FormatTimelineDate(day, zone)}\n{string.Join(" · ", totals)}\n{FormatTimelineCoverage(day)}";
    }

    private static string FormatTimelineDate(TimelineDay day, TimeZoneInfo zone) => $"{day.Date:yyyy-MM-dd} · {zone.DisplayName}";

    private static string FormatTimelineCoverage(TimelineDay day) => string.Join(" · ",
        day.ByStatus.Where(item => item.Key != ActivityStatuses.Completed)
            .Select(item => $"{TimelineStatusLabel(item.Key)} {FormatDuration(item.Value)}"));

    internal static string FormatDurationCard(TimeSpan duration) =>
        duration.TotalHours >= 1 ? $"{(long)duration.TotalHours}小时 {duration.Minutes}分 {duration.Seconds}秒" :
        OverviewDuration(duration);

    internal static string FormatDuration(TimeSpan duration) => $"{(long)duration.TotalHours} 小时 {duration.Minutes} 分 {duration.Seconds} 秒";

    internal static string TimelineStatusLabel(string status) => status switch
    {
        ActivityStatuses.NeedsReview => "待确认",
        ActivityStatuses.Idle => "闲置",
        ActivityStatuses.Paused => "暂停",
        ActivityStatuses.Locked => "锁屏",
        ActivityStatuses.Suspended => "休眠",
        ActivityStatuses.DesktopUnavailable => "桌面不可用",
        ActivityStatuses.PrivacyBlocked => "隐私拦截",
        ActivityStatuses.CaptureFailed => "采集失败",
        ActivityStatuses.AnalysisFailed => "识别失败",
        ActivityStatuses.Unknown => "归属未知",
        _ => "未观察"
    };
}
