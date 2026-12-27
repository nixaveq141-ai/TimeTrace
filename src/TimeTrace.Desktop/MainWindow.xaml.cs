using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TimeTrace.Core;
using TimeTrace.Models;
using TimeTrace.Storage;
using TimeTrace.Windows;
using TimeTrace.Windows.Capture;
using TimeTrace.Windows.Desktop;

namespace TimeTrace.Desktop;

public partial class MainWindow : Window
{
    private const int DisplaySettleMilliseconds = 1500;
    private readonly RecordingPreferencesFile recordingPreferencesFile;
    private RecordingPreferences recordingPreferences;
    private readonly StartupRegistration startupRegistration = new(Path.Combine(AppContext.BaseDirectory, "TimeTrace.Desktop.exe"));
    internal CaptureSession Recording { get; }
    private bool recognitionSelection;
    private bool recognizing;
    private string? captureInterruption;
    private WindowsDesktopMonitor? desktopMonitor;
    private HwndSource? windowSource;
    private int? lastDisplayCount;
    private long displayReadyAt;
    private readonly ExcludedApplicationsFile exclusionsFile = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "excluded-applications.txt"));
    private string[]? excludedApplications;
    private string[] excludedWebsites = [];
    private const string WebsiteRulePrefix = "site:";
    private bool exclusionsDirty;
    private readonly ModelSettingsFile modelSettingsFile;
    private readonly ManagedOllama ollama = new();
    private ModelSettings? modelSettings;
    private bool modelSettingsReadFailed;
    private readonly DispatcherTimer desktopRefresh = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "model-settings.json"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeTrace", "recording-preferences.json"), historyPath: DefaultHistoryPath)
    {
    }

    internal MainWindow(string modelSettingsPath, string recordingPreferencesPath,
        Func<CapturePrivacyGuard, CancellationToken, Task<Screenshot>>? captureScheduledFrame = null, string? historyPath = null)
    {
        this.historyPath = historyPath ?? Path.ChangeExtension(modelSettingsPath, ".history.db");
        this.captureScheduledFrame = captureScheduledFrame ??
            ((privacy, token) => ScreenCapture.CaptureAsync(privacy, token, scheduled: true));
        modelSettingsFile = new ModelSettingsFile(modelSettingsPath);
        recordingPreferencesFile = new RecordingPreferencesFile(recordingPreferencesPath);
        InitializeComponent();
        InitializeUpdates();
        recordingPreferences = LoadRecordingPreferences();
        LoadCapturePlan();
        InitializeSamplingDisplays();
        Recording = new CaptureSession(recordingPreferences.InitialState);
        Recording.Changed += RefreshRecordingStatus;
        RestoreRecording.IsChecked = recordingPreferences.RestoreState;
        SamplingInterval.Text = recordingPreferences.SamplingSeconds.ToString();
        IdleThreshold.Text = recordingPreferences.IdleSeconds.ToString();
        ReadStartupRegistration();
        LoadExclusions();
        LoadModelSettings();
        LoadReportSchedule();
        UpdateBackupStatus();
        RefreshRecordingStatus();
        Loaded += (_, _) => RequestOverviewRefresh(force: true);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                if (!recognizing && !automaticCapture)
                {
                    InterruptCapture("本次截图已取消。");
                }
                CloseModelSettings();
            }

            RefreshDesktopStatus();
            RequestOverviewRefresh(force: true);
        };
        desktopRefresh.Tick += async (_, _) =>
        {
            if (stopping) return;
            if (IsVisible || Recording.IsBusy || Recording.State is RecordingState.Recording or RecordingState.Paused)
            {
                RefreshDesktopStatus();
            }

            await TickSamplingAsync();
            if (stopping) return;
            if (scheduledReportTask.IsCompleted)
            {
                scheduledReportTask = TickReportScheduleAsync(DateTimeOffset.UtcNow);
                await scheduledReportTask;
            }
            if (stopping) return;
            RequestOverviewRefresh();
        };
    }

    internal void ToggleRecordingState()
    {
        if (Recording.State == RecordingState.Recording)
        {
            InterruptCapture("记录已暂停，本次请求已取消。");
        }

        Recording.Toggle();
        ResetSampling();
        RefreshCapturePresentation();
        if (recordingPreferences.RestoreState)
        {
            SaveRecordingPreferences(recordingPreferences with { LastState = Recording.State });
        }
    }

    private bool stopping;
    private Task? stopTask;
    private Task scheduledReportTask = Task.CompletedTask;
    private Task localBackupTask = Task.CompletedTask;
    private Task storageMaintenanceTask = Task.CompletedTask;
    private Task manualCloudTask = Task.CompletedTask;

    internal Task StopRecording()
    {
        if (stopTask is not null) return stopTask;
        stopping = true;
        IsEnabled = false;
        desktopRefresh.Stop();
        accountRefresh.Stop();
        accountRefreshRequest?.Cancel();
        InterruptCapture("正在退出，本次请求已取消。");
        (ModelSettingsPage.Content as ModelSettingsView)?.CancelRequests();
        reportPreviewView?.CloseView();
        scheduledReportRequest?.Cancel();
        manualCloudRequest?.Cancel();
        var recording = Recording.Stop();
        ObserveTimeline(DesktopAvailability.Ready);
        return stopTask = Task.WhenAll(recording, overviewReadTask, StopAutoCloudBackup(),
            scheduledReportTask, reportPreviewView?.GenerationTask ?? Task.CompletedTask,
            localBackupTask, storageMaintenanceTask, manualCloudTask);
    }

    internal string ToggleRecordingLabel => Recording.State switch
    {
        RecordingState.Recording => "暂停记录",
        RecordingState.Paused => "恢复记录",
        _ => "开始记录"
    };

    private void RefreshRecordingStatus()
    {
        ToggleRecording.Content = ToggleRecordingLabel;
        ToggleRecording.IsEnabled = Recording.State != RecordingState.Exiting;
        RefreshDesktopStatus();
    }

    private void ToggleRecordingClicked(object sender, RoutedEventArgs args) => ToggleRecordingState();

    private RecordingPreferences LoadRecordingPreferences()
    {
        try
        {
            return recordingPreferencesFile.Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            StartupStatus.Text = "无法读取启动偏好，本次从记录未开启状态启动。";
            return new RecordingPreferences(DisplayIds: []);
        }
    }

    private void RestoreRecordingChanged(object sender, RoutedEventArgs args)
    {
        SaveRecordingPreferences(recordingPreferences with { RestoreState = RestoreRecording.IsChecked == true, LastState = Recording.State });
        RestoreRecording.IsChecked = recordingPreferences.RestoreState;
    }

    private bool SaveRecordingPreferences(RecordingPreferences preferences)
    {
        try
        {
            recordingPreferencesFile.Save(preferences);
            recordingPreferences = preferences;
            StartupStatus.Text = "";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupStatus.Text = "无法保存记录偏好。下次启动将使用上次成功保存的设置。";
            return false;
        }
    }

    private void ReadStartupRegistration()
    {
        try
        {
            StartWithWindows.IsChecked = startupRegistration.IsEnabled();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupStatus.Text = "无法读取 Windows 启动项。";
        }
    }

    private void StartWithWindowsChanged(object sender, RoutedEventArgs args)
    {
        try
        {
            startupRegistration.SetEnabled(StartWithWindows.IsChecked == true);
            StartupStatus.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            StartWithWindows.IsChecked = StartWithWindows.IsChecked != true;
            StartupStatus.Text = error is InvalidOperationException ? error.Message : "无法更新 Windows 启动项，请检查启动设置权限。";
        }
    }

    internal void ShowFirstModelSetup()
    {
        if (modelSettings is null && !modelSettingsReadFailed && IsVisible)
        {
            ShowModelSettings(firstSetup: true);
        }
    }

    private void LoadModelSettings()
    {
        try
        {
            var settings = modelSettingsFile.Read();
            if ((recognizing || automaticCapture) && settings?.Vision != modelSettings?.Vision)
            {
                InterruptCapture("截图识别模型已更改，本次请求已取消。");
            }

            if (settings?.Vision != modelSettings?.Vision)
            {
                ResetSampling();
                if (modelSettings is not null && recordingPreferences.CloudConsent is not null)
                {
                    recordingPreferences = recordingPreferences with { CloudConsent = null, CloudContextConfirmed = false };
                    SaveRecordingPreferences(recordingPreferences);
                }
            }

            modelSettings = settings;
            modelSettingsReadFailed = false;
            var profiles = modelSettings ?? ModelSettings.Empty;
            ModelStatus.Text = $"截图识别 · {DescribeModel(profiles.Vision)}\n报告生成 · {DescribeModel(profiles.Report)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            modelSettingsReadFailed = true;
            if (recognizing || automaticCapture)
            {
                InterruptCapture("无法读取截图识别模型设置，本次请求已取消。");
            }

            ModelStatus.Text = "无法读取 AI 模型设置。请打开设置检查。";
        }

        UpdateSamplingDestination();
    }

    private static string DescribeModel(ModelProfile profile)
    {
        if (profile.Provider == ModelProvider.None)
        {
            return "暂未配置";
        }

        var provider = profile.Provider == ModelProvider.Ollama ? "本机" : "云端";
        var tested = profile.TestPassed ? "上次测试通过" : "尚未通过测试";
        return $"{provider} · {profile.Model} · {tested}";
    }

    private void OpenModelSettings(object sender, RoutedEventArgs args) => ShowModelSettings();

    private void ShowModelSettings(bool firstSetup = false)
    {
        if (ModelSettingsPage.Content is ModelSettingsView)
        {
            SettingsNavigation.IsChecked = true;
            return;
        }

        var cloudAllowed = !modelSettingsReadFailed &&
            modelSettings?.Vision is { Provider: ModelProvider.Cloud } vision && recordingPreferences.AllowsAutomaticCapture(vision);
        var view = new ModelSettingsView(modelSettingsFile, modelSettings, modelSettingsReadFailed, ollama,
            cloudAllowed, ConfirmScheduledCloudCapture, SaveScheduledCloudConsent);
        view.SettingsSaved += LoadModelSettings;
        view.CloseRequested += () =>
        {
            CloseModelSettings();
            if (firstSetup) OverviewNavigation.IsChecked = true;
            else ConfigureModelsButton.Focus();
        };
        ModelSettingsPage.Content = view;
        SettingsNavigation.IsChecked = true;
    }

    private void CloseModelSettings()
    {
        if (ModelSettingsPage.Content is not ModelSettingsView view) return;
        ModelSettingsPage.Content = null;
        view.CloseView();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        windowSource = HwndSource.FromHwnd(handle);
        if (windowSource is null)
        {
            DesktopStatus.Text = "无法连接到 Windows 窗口，暂不能截图。";
            return;
        }

        var workArea = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var available = windowSource.CompositionTarget.TransformFromDevice.Transform(new Vector(workArea.Width, workArea.Height));
        Width = Math.Max(MinWidth, Math.Min(Width, available.X));
        Height = Math.Max(MinHeight, Math.Min(Height, available.Y));

        desktopMonitor = new WindowsDesktopMonitor(handle);
        desktopMonitor.Changed += OnDesktopChanged;
        windowSource.AddHook(ObserveWindowMessage);
        desktopRefresh.Start();
        RefreshDesktopStatus();
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseModelSettings();
        activityTimelineView?.CloseView();
        reportHistoryView?.CloseView();
        reportPreviewView?.CloseView();
        ollama.Dispose();
        desktopRefresh.Stop();
        windowSource?.RemoveHook(ObserveWindowMessage);
        desktopMonitor?.Dispose();
        desktopMonitor = null;
        base.OnClosed(e);
    }

    private nint ObserveWindowMessage(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        desktopMonitor?.ObserveWindowMessage(message, parameter);
        return 0;
    }

    private void OnDesktopChanged(DesktopChange change)
    {
        if (change == DesktopChange.Foreground)
        {
            foregroundRevision++;
            if (automaticCapture && desktopMonitor?.HasFullscreenForeground() == true)
                InterruptCapture(FullscreenCapturePause);
        }
        else if (change == DesktopChange.Display)
        {
            InvalidateDisplay("显示配置或缩放发生变化，请重新选择截图目标。");
        }
        else if (change is DesktopChange.Session or DesktopChange.Power)
        {
            ResetSampling();
            displayReadyAt = Environment.TickCount64 + DisplaySettleMilliseconds;
            InterruptCapture("Windows 会话或电源状态发生变化，本次请求已取消。");
        }

        var availability = RefreshDesktopStatus(foregroundBoundary: change == DesktopChange.Foreground);
        var eventDetail = change switch
        {
            DesktopChange.Session => $"Windows 会话变化 · {DescribeAvailability(availability)}",
            DesktopChange.Power => $"Windows 电源状态变化 · {DescribeAvailability(availability)}",
            DesktopChange.Display => "Windows 显示配置或缩放已变化",
            _ => null
        };
        if (eventDetail is not null)
        {
            DesktopEvent.Text = $"最近系统事件 · {DateTime.Now:HH:mm:ss} · {eventDetail}";
        }
    }

    private DesktopAvailability RefreshDesktopStatus(bool foregroundBoundary = false)
    {
        if (desktopMonitor is not { } monitor)
        {
            if (Recording.State == RecordingState.Exiting) ObserveTimeline(DesktopAvailability.SessionNotificationsUnavailable);
            CaptureButton.IsEnabled = false;
            RecognizeNow.IsEnabled = false;
            RefreshCapturePresentation();
            return DesktopAvailability.SessionNotificationsUnavailable;
        }

        var availability = monitor.Availability;
        if (availability != DesktopAvailability.Ready)
        {
            ObserveTimeline(availability);
            CaptureButton.IsEnabled = false;
            RecognizeNow.IsEnabled = false;
            DesktopStatus.Text = $"桌面状态 · {DescribeAvailability(availability)}";
            InterruptCapture($"{DescribeAvailability(availability)}，本次截图已取消。");
            RefreshCapturePresentation();
            return availability;
        }

        var displayCount = monitor.DisplayCount;
        if (lastDisplayCount.HasValue && displayCount != lastDisplayCount.Value)
        {
            InvalidateDisplay("显示器数量发生变化，请重新选择截图目标。");
        }

        lastDisplayCount = displayCount;
        var application = monitor.GetForegroundApplication() ?? "未知";
        var idleDuration = monitor.GetIdleDuration();
        ObserveTimeline(availability, idleDuration, foregroundBoundary);
        var idle = idleDuration is { } duration ? $"{(long)duration.TotalSeconds} 秒" : "未知";
        var settling = Environment.TickCount64 < displayReadyAt;
        var stability = settling ? " · 正在更新显示配置" : "";
        DesktopStatus.Text = $"桌面可用 · 前台 {application} · 无输入 {idle} · {displayCount} 块显示器{stability}";
        CaptureButton.IsEnabled = excludedApplications is not null && !exclusionsDirty && !Recording.IsBusy &&
            Recording.State is RecordingState.NotStarted or RecordingState.Recording &&
            CaptureSelection.Visibility != Visibility.Visible && !settling;
        RecognizeNow.IsEnabled = CaptureButton.IsEnabled && Recording.State == RecordingState.Recording;
        RefreshCapturePresentation();
        return availability;
    }

    private void LoadExclusions()
    {
        try
        {
            var saved = exclusionsFile.Read();
            var websites = saved.Where(line => line.StartsWith(WebsiteRulePrefix, StringComparison.Ordinal))
                .Select(line => line[WebsiteRulePrefix.Length..]);
            var applications = saved.Where(line => !line.StartsWith(WebsiteRulePrefix, StringComparison.Ordinal));
            excludedWebsites = WebsiteExclusions.Parse(websites);
            excludedApplications = ParseExclusions(applications);
            ExcludedApplicationInput.Text = string.Join(Environment.NewLine, excludedApplications);
            ExcludedWebsiteInput.Text = string.Join(Environment.NewLine, excludedWebsites);
            exclusionsDirty = false;
            ShowExclusionsStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            PrivacyStatus.Text = "无法读取排除规则。请检查内容并保存规则后再截图。";
            CaptureStatus.Text = PrivacyStatus.Text;
        }
    }

    private void ExclusionsChanged(object sender, RoutedEventArgs args)
    {
        exclusionsDirty = true;
        if (IsLoaded)
        {
            ResetSampling();
            InterruptCapture("排除规则尚未保存，请先保存再截图。");
            PrivacyStatus.Text = "排除规则有未保存的修改。";
            RefreshDesktopStatus();
        }
    }

    private void SaveExclusions(object sender, RoutedEventArgs args)
    {
        if (Recording.IsBusy && !automaticCapture)
        {
            return;
        }

        try
        {
            var next = ParseExclusions(ExcludedApplicationInput.Text.Split('\n'));
            var websites = WebsiteExclusions.Parse(ExcludedWebsiteInput.Text.Split('\n'));
            exclusionsFile.Save(next.Concat(websites.Select(site => WebsiteRulePrefix + site)));
            excludedApplications = next;
            excludedWebsites = websites;
            exclusionsDirty = false;
            ResetSampling();
            if (automaticCapture)
            {
                InterruptCapture("排除规则已更新，本轮采样已取消。");
            }

            if (CaptureSelection.Visibility == Visibility.Visible)
            {
                HideCaptureSelection();
            }

            ShowExclusionsStatus();
            CaptureStatus.Text = "排除规则已保存。";
        }
        catch (ArgumentException error)
        {
            PrivacyStatus.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PrivacyStatus.Text = "无法保存排除规则，当前生效的规则未更新。";
        }

        RefreshDesktopStatus();
    }

    private static string[] ParseExclusions(IEnumerable<string> entries)
    {
        var names = entries.Select(entry => entry.Trim()).Where(entry => entry.Length != 0).ToArray();
        if (names.Any(name => name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                              CapturePrivacyGuard.NormalizeApplication(name).Trim().Length == 0 ||
                              name is "." or ".."))
        {
            throw new ArgumentException("每行请输入一个有效的可执行文件名。");
        }

        return names.DistinctBy(CapturePrivacyGuard.NormalizeApplication, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void ShowExclusionsStatus()
    {
        PrivacyStatus.Text = $"生效规则 · 应用 {excludedApplications?.Length ?? 0} 条 · 网站 {excludedWebsites.Length} 条";
    }

    private void InvalidateDisplay(string reason)
    {
        displayReadyAt = Environment.TickCount64 + DisplaySettleMilliseconds;
        ResetSampling();
        displaySettingsNeedRefresh = true;
        InterruptCapture(reason);
    }

    private void InterruptCapture(string reason)
    {
        if (automaticCapture)
        {
            ResetSampling();
        }
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            HideCaptureSelection();
            CaptureStatus.Text = reason;
        }

        if (Recording.IsBusy && !Recording.IsCancelling)
        {
            captureInterruption = reason;
            CaptureStatus.Text = reason;
            Recording.Cancel();
        }
    }

    private static string DescribeAvailability(DesktopAvailability availability) => availability switch
    {
        DesktopAvailability.Ready => "桌面可用",
        DesktopAvailability.Locked => "Windows 已锁屏",
        DesktopAvailability.Disconnected => "Windows 会话已断开",
        DesktopAvailability.Suspended => "Windows 正在进入睡眠",
        DesktopAvailability.InputDesktopUnavailable => "当前无法访问输入桌面",
        _ => "无法监测 Windows 会话"
    };

    private void OpenCaptureSelection(object sender, RoutedEventArgs args) => BeginTargetSelection(recognition: false);
    private void RecognizeNowClicked(object sender, RoutedEventArgs args) => RequestRecognition();

    internal void RequestRecognition() => BeginTargetSelection(recognition: true);

    private void BeginTargetSelection(bool recognition)
    {
        RefreshDesktopStatus();
        if (!(recognition ? RecognizeNow.IsEnabled : CaptureButton.IsEnabled))
        {
            return;
        }

        if (recognition && (modelSettingsReadFailed || modelSettings?.Vision is not { TestPassed: true, Provider: not ModelProvider.None }))
        {
            CaptureStatus.Text = "请在「设置 → 配置 AI 模型」中保存已通过测试的截图识别模型。";
            return;
        }

        recognitionSelection = recognition;
        ConfirmCapture.Content = recognition ? "识别所选目标" : "截取所选目标";
        CaptureTargetList.ItemsSource = CaptureTargets.ListDisplays().Concat(CaptureTargets.ListWindows()).ToArray();
        CaptureSelection.Visibility = Visibility.Visible;
        CaptureStatus.Text = "请选择一块显示器或一个窗口。";
        RefreshDesktopStatus();
        if (CaptureSelection.Visibility == Visibility.Visible)
        {
            CaptureTargetList.Focus();
            CaptureSelection.BringIntoView();
        }
    }

    private void CaptureTargetChanged(object sender, RoutedEventArgs args) =>
        ConfirmCapture.IsEnabled = CaptureTargetList.SelectedItem is CaptureTarget;

    private void CancelSelection(object sender, RoutedEventArgs args)
    {
        HideCaptureSelection();
        CaptureStatus.Text = "已取消截图。";
        RefreshDesktopStatus();
    }

    private void HideCaptureSelection()
    {
        CaptureSelection.Visibility = Visibility.Collapsed;
        CaptureTargetList.ItemsSource = null;
    }

    private async void CaptureSelected(object sender, RoutedEventArgs args)
    {
        var availability = RefreshDesktopStatus();
        if (Recording.IsBusy || exclusionsDirty || excludedApplications is not { } activeRules ||
            availability != DesktopAvailability.Ready ||
            Environment.TickCount64 < displayReadyAt || CaptureSelection.Visibility != Visibility.Visible ||
            CaptureTargetList.SelectedItem is not CaptureTarget target)
        {
            return;
        }

        var profile = recognitionSelection ? modelSettings?.Vision : null;
        if (recognitionSelection && (profile is not { TestPassed: true, Provider: not ModelProvider.None } ||
            Recording.State != RecordingState.Recording))
        {
            InterruptCapture("请先开始记录并配置已通过测试的截图识别模型。");
            return;
        }

        try
        {
            if (profile is not null && !ConfirmRecognition(profile, target))
            {
                return;
            }
        }
        catch (ArgumentException error)
        {
            InterruptCapture(error.Message);
            return;
        }

        if (CaptureSelection.Visibility != Visibility.Visible || CaptureTargetList.SelectedItem != target ||
            (profile is not null && (modelSettingsReadFailed || profile != modelSettings?.Vision)))
        {
            return;
        }

        HideCaptureSelection();
        await RunManualCaptureAsync(target, profile, activeRules);
    }

    private async Task RunManualCaptureAsync(CaptureTarget target, ModelProfile? profile, string[] activeRules)
    {
        captureInterruption = null;
        recognizing = profile is not null;
        using var attempt = Recording.TryBegin(requiresRecording: recognizing);
        if (attempt is null)
        {
            recognizing = false;
            return;
        }

        var token = attempt.Token;
        var observedAt = Environment.TickCount64;
        ApplyExclusions.IsEnabled = false;
        ExcludedApplicationInput.IsEnabled = false;
        ExcludedWebsiteInput.IsEnabled = false;
        CaptureEvent? source = null;
        try
        {
            EnsureEligible();
            CaptureStatus.Text = "正在截取所选目标。";
            if (profile is not null)
                source = CreateRecognitionSource(target, desktopMonitor?.GetCaptureApplication(target), activeRules, "Immediate");
            using var privacy = new CapturePrivacyGuard(target, activeRules, excludedWebsites);
            var image = await ScreenCapture.CaptureAsync(privacy, token);
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                ValidateFrame();
                if (profile is null || source is null)
                {
                    CaptureStatus.Text = $"截图完成 · {image.Width} × {image.Height} · JPEG {image.Jpeg.Length / 1024.0:0.0} KB";
                }
                else
                {
                    CaptureStatus.Text = "正在识别所选目标。";
                    if (source.ObservationId != ObserveCaptureTarget(target)) source = source with { ObservationId = null };
                    var result = await RecognizeScreenshotAsync(profile, image, source, ValidateFrame, token);
                    ValidateFrame();
                    var saved = SaveRecognition(source.Id, [result.Sample], token);
                    NoteCaptureOutcome(result.Sample.Recognition is null ? CaptureOutcome.ModelFailed :
                        saved.Saved ? CaptureOutcome.Success : CaptureOutcome.StorageFailed, observedAt);
                    CaptureStatus.Text = $"{result.Feedback}\n{saved.Feedback}";
                }
            }
            finally
            {
                Array.Clear(image.Jpeg);
            }

            void ValidateFrame()
            {
                EnsureEligible();
                ScreenCapture.ValidateForDelivery(privacy, token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException || token.IsCancellationRequested)
        {
            CaptureStatus.Text = captureInterruption ?? "已取消截图。";
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            if (profile is not null)
            {
                if (source is not null) SaveCaptureBoundary(source, error);
                NoteCaptureOutcome(error is CapturePrivacyException ? CaptureOutcome.PrivacyBlocked :
                    CaptureOutcome.CaptureFailed, observedAt);
            }
            CaptureStatus.Text = DescribeCaptureFailure(error);
        }
        finally
        {
            recognizing = false;
            ApplyExclusions.IsEnabled = true;
            ExcludedApplicationInput.IsEnabled = true;
            ExcludedWebsiteInput.IsEnabled = true;
        }

        void EnsureEligible()
        {
            RefreshDesktopStatus();
            if (profile is not null && profile != modelSettings?.Vision)
            {
                InterruptCapture("截图识别模型已更改，本次请求已取消。");
            }
            if (profile is not null && IdleBlockReason() is { } reason)
            {
                InterruptCapture(reason);
            }

            token.ThrowIfCancellationRequested();
        }
    }

    private static bool IsCaptureFailure(Exception error) => error is TimeoutException or ModelTestException or
        Win32Exception or NotSupportedException or InvalidOperationException or IOException or COMException or
        UnauthorizedAccessException or ArgumentException;

    private static string DescribeCaptureFailure(Exception error)
    {
        Debug.WriteLine($"Capture failed: {error.GetType().Name} (0x{error.HResult:X8})");
        return error switch
        {
            TimeoutException => "等待截图超时，请确认目标可见后重试。",
            ModelTestException { Issue: ModelTestIssue.Timeout } => "识别超时。请检查模型响应后重试。",
            ModelTestException { Issue: ModelTestIssue.InvalidKey } => "识别失败。请在模型设置中检查密钥。",
            ModelTestException { Issue: ModelTestIssue.NoVision } => "模型不支持图片。请在模型设置中更换视觉模型。",
            ModelTestException { Issue: ModelTestIssue.InvalidResponse } => "模型没有返回可用的活动摘要。",
            ModelTestException => "识别失败。请在「设置 → 配置 AI 模型」中检查并测试当前模型。",
            Win32Exception => "识别失败。请在模型设置中检查 Windows 保存的密钥。",
            NotSupportedException or InvalidOperationException => error.Message,
            _ => "无法截取画面，请重新选择屏幕或窗口。"
        };
    }

    private bool ConfirmRecognition(ModelProfile profile, CaptureTarget target)
    {
        var endpoint = ModelEndpoint.Parse(profile.Provider, profile.Endpoint);
        if (profile.Provider != ModelProvider.Cloud)
        {
            return true;
        }

        var destination = ModelEndpoint.Chat(profile.Provider, endpoint);
        return NoticeWindow.Confirm(this, "确认发送真实截图",
            $"将向以下地址发送「{target.Label}」的一帧、可用的应用名和少量近期归属及动作标签。服务商可能计费。\n\n{destination}",
            "发送截图");
    }
}
