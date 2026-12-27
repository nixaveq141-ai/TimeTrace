using TimeTrace.Core;

namespace TimeTrace.Desktop;

public partial class MainWindow
{
    private sealed record CaptureIndicator(string Title, string Detail, bool BlocksManual = false);
    private enum CaptureOutcome { None, Success, CaptureFailed, StorageFailed, ModelFailed, PrivacyBlocked }

    private CaptureOutcome lastCaptureOutcome;
    private long lastCaptureOutcomeAt = long.MinValue;
    private DateOnly? overviewDate;
    private long nextOverviewRefresh;
    private bool overviewRefreshRequested;
    private Task overviewReadTask = Task.CompletedTask;

    internal event Action? CapturePresentationChanged;
    internal string RecordingDescription => RecordingStatus.Text;

    private void RefreshCapturePresentation()
    {
        var indicator = Recording.State switch
        {
            RecordingState.NotStarted => new CaptureIndicator("记录未开启", "开始记录后，可以定时采集或立即识别。"),
            RecordingState.Paused => new CaptureIndicator("记录已暂停", "恢复记录后会继续采集。"),
            RecordingState.Exiting => new CaptureIndicator("正在退出", "正在释放采集资源。"),
            _ => GetRecordingIndicator()
        };

        var titleChanged = RecordingStatus.Text != indicator.Title;
        if (titleChanged) RecordingStatus.Text = indicator.Title;
        if (AutomaticStatus.Text != indicator.Detail) AutomaticStatus.Text = indicator.Detail;
        if (titleChanged) CapturePresentationChanged?.Invoke();
    }

    private CaptureIndicator GetRecordingIndicator()
    {
        var block = AutomaticBlock(modelSettings?.Vision);
        if (block is { BlocksManual: true }) return block;
        if (Recording.IsCancelling) return new("正在取消请求", "当前请求正在结束。");
        if (Recording.IsBusy && (recognizing || block is null))
            return new("正在采集", "正在取帧或等待视觉模型返回。");
        if (block is { Detail: FullscreenCapturePause }) return block;
        if (excludedApplications is { } rules && IsExcludedApplication(desktopMonitor?.GetForegroundApplication(), rules))
            return new("隐私拦截", "前台应用命中排除规则，受影响的画面会跳过。");

        return lastCaptureOutcome switch
        {
            CaptureOutcome.PrivacyBlocked => new("隐私拦截", "最近一次采集跳过了可能包含排除应用的画面。"),
            CaptureOutcome.ModelFailed => new("识别失败", "最近一次识别未成功。可在模型设置中复测视觉模型。"),
            CaptureOutcome.CaptureFailed => new("采集失败", "最近一次取帧未成功。可检查显示器及采集明细。"),
            CaptureOutcome.StorageFailed => new("活动保存失败", "最近一次识别结果无法写入本地活动库。"),
            _ => block ?? new("定时采集运行中", $"每 {recordingPreferences.SamplingSeconds} 秒采集一次所选显示器。")
        };
    }

    private void NoteCaptureOutcome(CaptureOutcome outcome, long observedAt)
    {
        if (outcome == CaptureOutcome.None || observedAt < lastCaptureOutcomeAt) return;
        lastCaptureOutcome = outcome;
        lastCaptureOutcomeAt = observedAt;
        RefreshCapturePresentation();
    }

    private void RequestOverviewRefresh(bool force = false)
    {
        if (!IsLoaded || !IsVisible || Recording.State == RecordingState.Exiting) return;
        var now = Environment.TickCount64;
        if (!force && now < nextOverviewRefresh) return;
        nextOverviewRefresh = now + 5000;
        overviewRefreshRequested = true;
        if (overviewReadTask.IsCompleted) overviewReadTask = ReadOverviewAsync();
    }

    private async Task ReadOverviewAsync()
    {
        while (overviewRefreshRequested && IsVisible && Recording.State != RecordingState.Exiting)
        {
            overviewRefreshRequested = false;
            var now = DateTimeOffset.UtcNow;
            var zone = TimeZoneInfo.Local;
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            if (overviewDate != date)
            {
                overviewDate = date;
                OverviewDate.Text = $"{date:yyyy-MM-dd} · {zone.DisplayName}";
                ClearOverview("正在读取今日活动…");
            }

            try
            {
                var store = History;
                var overview = await Task.Run(() => store.GetTodayOverview(now, zone));
                if (CanPublishOverview()) ShowOverview(overview);
            }
            catch (Exception error) when (IsHistoryFailure(error) || error is ArgumentException)
            {
                if (CanPublishOverview()) ClearOverview("暂时无法读取今日活动。");
            }
        }
    }

    private bool CanPublishOverview() =>
        !overviewRefreshRequested && IsVisible && Recording.State != RecordingState.Exiting;

    private void ShowOverview(TodayOverview overview)
    {
        var categories = overview.Timeline.ByCategory;
        OverviewWork.Text = OverviewDuration(categories.GetValueOrDefault(ActivityCategories.Work));
        OverviewStudy.Text = OverviewDuration(categories.GetValueOrDefault(ActivityCategories.Study));
        OverviewLife.Text = OverviewDuration(categories.GetValueOrDefault(ActivityCategories.Life));
        OverviewOther.Text = OverviewDuration(categories.GetValueOrDefault(ActivityCategories.Other));
        OverviewActivityCount.Text = $"今日活动 {overview.ActivityCount} 条";
        OverviewReviewButton.Content = $"待确认 {overview.NeedsReviewCount} 条";
        OverviewReviewButton.IsEnabled = overview.NeedsReviewCount > 0;

        var statuses = overview.Timeline.ByStatus;
        var details = new List<string>
        {
            $"活动观察时长 {OverviewDuration(overview.Timeline.ActiveObservationDuration)}",
            $"待确认时长 {OverviewDuration(statuses.GetValueOrDefault(ActivityStatuses.NeedsReview))}",
            $"归属未知 {OverviewDuration(statuses.GetValueOrDefault(ActivityStatuses.Unknown))}",
            $"未观察 {OverviewDuration(statuses.GetValueOrDefault(ActivityStatuses.Unobserved))}"
        };
        details.AddRange(statuses.Where(item => item.Key is not (ActivityStatuses.Completed or ActivityStatuses.NeedsReview
                or ActivityStatuses.Unobserved or ActivityStatuses.Unknown))
            .Select(item => $"{TimelineStatusLabel(item.Key)} {OverviewDuration(item.Value)}"));
        OverviewCoverage.Text = string.Join(" · ", details);
        OverviewMessage.Text = overview.ActivityCount == 0 ? "今天还没有活动记录。" : "";
    }

    private void ClearOverview(string message)
    {
        OverviewWork.Text = OverviewStudy.Text = OverviewLife.Text = OverviewOther.Text = "—";
        OverviewActivityCount.Text = OverviewCoverage.Text = "";
        OverviewReviewButton.Content = "待确认活动";
        OverviewReviewButton.IsEnabled = false;
        OverviewMessage.Text = message;
    }

    private static string OverviewDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分" :
        duration.TotalMinutes >= 1 ? $"{duration.Minutes} 分 {duration.Seconds} 秒" :
        $"{duration.Seconds} 秒";
}
